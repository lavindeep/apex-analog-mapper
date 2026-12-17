using System.Net.Http;
using ApexMapper.App.Model;
using ApexMapper.App.Storage;
using ApexMapper.App.ViewModels;
using ApexMapper.Windows.Session;
using Xunit;

namespace ApexMapper.App.Tests.ViewModels;

public sealed class UpdatesViewModelTests : IDisposable
{
    private readonly AppHarness _h = new();

    public void Dispose() => _h.Dispose();

    private UpdatesViewModel Create(AppHarness? h = null)
    {
        h ??= _h;
        return new UpdatesViewModel(h.Services, h.Workspace, h.SavedSettings);
    }

    [Fact]
    public void A_launch_asks_for_a_newer_version_and_keeps_the_answer_for_six_hours()
    {
        _h.Updates.Newest = "0.5.1";

        var updates = Create();

        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Download now and install on restart"), updates.Status);
        Assert.Equal("Update", updates.ActText);
        Assert.Equal((_h.Clock, "0.5.1"), (_h.SavedSettings.UpdateCheckedAt, _h.SavedSettings.UpdateFound));

        _h.Clock += UpdatesViewModel.CacheFor - TimeSpan.FromMinutes(1);
        _h.Updates.Newest = "0.5.2";
        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Download now and install on restart"), Create().Status);
        Assert.Single(_h.Updates.Asked);

        _h.Clock += TimeSpan.FromMinutes(1);
        Assert.Equal(new Notice(Severity.Info, "Version 0.5.2 available", "Download now and install on restart"), Create().Status);
        Assert.Equal(2, _h.Updates.Asked.Count);
    }

    [Fact]
    public void The_launch_check_runs_behind_the_window_and_the_card_follows_its_answer()
    {
        _h.Updates.Newest = "0.5.1";
        _h.Updates.Hold = new TaskCompletionSource();
        var setup = new SetupViewModel(_h.Services, _h.Workspace, _h.SavedSettings);
        var updates = setup.Updates;
        Assert.Equal(new Notice(Severity.Busy, "Checking for updates"), updates.Status);
        Assert.Null(updates.ActText);
        var raised = new List<string?>();
        setup.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        updates.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        updates.Act.CanExecuteChanged += (_, _) => raised.Add(nameof(updates.Act));

        _h.Updates.Hold.SetResult();

        Assert.Equal("Update", updates.ActText);
        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Download now and install on restart"), updates.Notice);
        Assert.Contains(nameof(updates.Status), raised);
        Assert.Contains(nameof(updates.Spoken), raised);
        Assert.Contains(nameof(updates.ActText), raised);
        Assert.Contains(nameof(updates.Act), raised);
    }

    [Fact]
    public void An_answer_saved_by_a_clock_that_ran_ahead_is_not_trusted()
    {
        _h.Services.Settings.Save(new AppSettings(UpdateCheckedAt: _h.Clock.AddDays(30)));

        Create();

        Assert.Single(_h.Updates.Asked);
    }

    [Fact]
    public void A_saved_answer_this_copy_has_caught_up_with_reads_as_the_newest()
    {
        _h.Services.Settings.Save(new AppSettings(UpdateCheckedAt: _h.Clock, UpdateFound: "0.5.0"));

        var updates = Create();

        Assert.Empty(_h.Updates.Asked);
        Assert.Equal(new Notice(Severity.Success, "Up to date"), updates.Status);
        Assert.Equal("Check for updates", updates.ActText);
    }

    [Fact]
    public void A_launch_check_that_fails_is_only_logged_and_one_the_user_asked_for_says_why()
    {
        _h.Updates.Fault = new HttpRequestException("No such host is known.");

        var updates = Create();

        Assert.Null(updates.Status);
        Assert.Contains("Update check failed: No such host is known.", _h.Log);
        Assert.Null(_h.SavedSettings.UpdateCheckedAt);

        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Error, "Can't reach GitHub", "Check your connection and try again"), updates.Status);

        _h.Updates.Fault = null;
        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Success, "Up to date"), updates.Status);
    }

    [Fact]
    public void Update_downloads_and_the_new_version_installs_on_a_restart_that_waits_for_mapping_to_stop()
    {
        _h.Updates.Newest = "0.5.1";
        var updates = Create();
        _h.Updates.Hold = new TaskCompletionSource();
        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Download now and install on restart"), updates.Notice);

        updates.Act.Execute(null);
        var raised = new List<string?>();
        updates.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        _h.Updates.Progress!(42);
        Assert.Equal(new Notice(Severity.Busy, "Downloading 0.5.1 (42%)") { SpokenTitle = "Downloading version 0.5.1" }, updates.Status);
        Assert.Contains(nameof(updates.Status), raised);
        Assert.Contains(nameof(updates.Notice), raised);
        Assert.Equal(new Notice(Severity.Busy, "Downloading 0.5.1 (42%)") { SpokenTitle = "Downloading version 0.5.1" }, updates.Notice);
        Assert.Equal("Downloading version 0.5.1", updates.Spoken);
        Assert.Equal(updates.Spoken, updates.Notice?.SpokenTitle);
        Assert.Null(updates.ActText);
        _h.Workspace.Session = SessionState.Running;
        _h.Updates.Hold.SetResult();

        Assert.Equal("Restart and update", updates.ActText);
        Assert.Equal(new Notice(Severity.Success, "Version 0.5.1 installs on restart", "Stop mapping before restarting"), updates.Status);
        Assert.False(updates.Act.CanExecute(null));

        _h.Workspace.ProfileUnsaved = true;
        Assert.Equal(new Notice(Severity.Success, "Version 0.5.1 installs on restart", "Stop mapping and save or discard changes before restarting"), updates.Status);
        _h.Workspace.Session = SessionState.Idle;
        Assert.Equal(new Notice(Severity.Success, "Version 0.5.1 installs on restart", "Save or discard changes before restarting"), updates.Status);
        Assert.False(updates.Act.CanExecute(null));

        _h.Workspace.ProfileUnsaved = false;
        updates.Act.Execute(null);
        Assert.Equal((1, 1), (_h.Updates.Installs, _h.Closes));
        Assert.Equal(new Notice(Severity.Busy, "Closing to install version 0.5.1"), updates.Status);
        Assert.False(updates.Act.CanExecute(null));
    }

    [Fact]
    public void An_update_cannot_start_while_mapping_and_a_failed_download_can_be_tried_again()
    {
        _h.Updates.Newest = "0.5.1";
        var updates = Create();
        _h.Workspace.Session = SessionState.Running;

        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Stop mapping to update"), updates.Status);
        Assert.False(updates.Act.CanExecute(null));

        var raised = new List<string?>();
        updates.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        updates.Act.CanExecuteChanged += (_, _) => raised.Add(nameof(updates.Act));
        _h.Workspace.Session = SessionState.Idle;
        Assert.Contains(nameof(updates.Status), raised);
        Assert.Contains(nameof(updates.Spoken), raised);
        Assert.Contains(nameof(updates.Act), raised);

        _h.Updates.Fault = new HttpRequestException("The connection was reset.");
        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Error, "Download failed", "Press Update to retry"), updates.Status);
        Assert.Equal("Update", updates.ActText);
        Assert.Equal(0, _h.Updates.Installs);
        _h.Workspace.Session = SessionState.Running;
        Assert.Equal(new Notice(Severity.Error, "Download failed", "Stop mapping, then press Update to retry"), updates.Status);
        _h.Workspace.Session = SessionState.Idle;

        _h.Updates.Fault = null;
        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Success, "Version 0.5.1 installs on restart"), updates.Status);
    }

    [Fact]
    public void An_updater_that_cannot_start_says_so_and_leaves_the_app_open()
    {
        _h.Updates.Newest = "0.5.1";
        var updates = Create();
        updates.Act.Execute(null);
        _h.Updates.Fault = new InvalidOperationException("Update.exe was not found.");
        var raised = new List<string?>();
        updates.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        updates.Act.Execute(null);

        Assert.Equal(new Notice(Severity.Error, "Update failed", "Reopen Apex Analog Mapper to install it. Check the log for details."), updates.Status);
        Assert.Contains(nameof(updates.Status), raised);
        Assert.Contains(nameof(updates.Spoken), raised);
        Assert.Equal("Restart and update", updates.ActText);
        Assert.Equal((0, 0), (_h.Updates.Installs, _h.Closes));

        _h.Updates.Fault = null;
        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Busy, "Closing to install version 0.5.1"), updates.Status);
        Assert.Equal((1, 1), (_h.Updates.Installs, _h.Closes));
    }

    [Fact]
    public void A_release_withdrawn_before_the_download_leaves_this_copy_the_newest()
    {
        _h.Updates.Newest = "0.5.1";
        var updates = Create();
        _h.Updates.Newest = null;

        updates.Act.Execute(null);

        Assert.Equal(new Notice(Severity.Info, "Update withdrawn", "You're up to date"), updates.Status);
        Assert.Equal(updates.Status, updates.Notice);
        Assert.Equal("Check for updates", updates.ActText);

        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Success, "Up to date"), updates.Status);
        Assert.Equal(updates.Status, updates.Notice);
    }

    [Fact]
    public void A_release_offers_test_versions_only_when_asked_and_a_test_version_always_does()
    {
        var updates = Create();
        Assert.True(updates.CanChoosePrereleases);
        Assert.Equal([false], _h.Updates.Asked);

        updates.Prereleases = true;
        Assert.True(_h.SavedSettings.Prereleases);
        Assert.Equal([false, true], _h.Updates.Asked);

        using var alpha = new AppHarness("0.5.0-alpha");
        alpha.Updates.NewestTest = "0.5.0-alpha.2";
        var test = Create(alpha);
        Assert.False(test.CanChoosePrereleases);
        test.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Success, "Version 0.5.0-alpha.2 installs on restart"), test.Status);
    }

    [Fact]
    public void Turning_test_versions_off_while_github_answers_asks_again()
    {
        _h.Services.Settings.Save(new AppSettings(Prereleases: true));
        _h.Updates.NewestTest = "0.5.1-beta.1";
        var answer = _h.Updates.Hold = new TaskCompletionSource();
        var updates = Create();

        updates.Prereleases = false;
        _h.Updates.Hold = null;
        answer.SetResult();

        Assert.Equal([true, false], _h.Updates.Asked);
        Assert.Equal(new Notice(Severity.Success, "Up to date"), updates.Status);
        Assert.Null(_h.SavedSettings.UpdateFound);
    }

    [Fact]
    public void With_the_launch_check_off_the_app_looks_only_when_asked()
    {
        _h.Updates.Newest = "0.5.1";
        var updates = Create();
        updates.CheckOnLaunch = false;
        Assert.False(_h.SavedSettings.CheckForUpdates);
        _h.Clock += UpdatesViewModel.CacheFor;

        updates = Create();
        Assert.Single(_h.Updates.Asked);
        Assert.Null(updates.Status);

        updates.Act.Execute(null);
        Assert.Equal(new Notice(Severity.Info, "Version 0.5.1 available", "Download now and install on restart"), updates.Status);
    }

    [Fact]
    public void Settings_that_could_not_be_read_hold_back_the_launch_check()
    {
        var updates = new UpdatesViewModel(_h.Services, new Workspace { SettingsUnread = true }, new AppSettings());

        Assert.Empty(_h.Updates.Asked);

        updates.Act.Execute(null);
        Assert.Single(_h.Updates.Asked);
    }

    [Fact]
    public void A_copy_that_was_not_installed_never_looks()
    {
        _h.Updates.Installed = false;

        var updates = Create();

        Assert.Empty(_h.Updates.Asked);
        Assert.Null(updates.ActText);
        Assert.False(updates.CanChoosePrereleases);
        Assert.Equal(new Notice(Severity.Info, "Install Apex Analog Mapper to get updates", "Download ApexAnalogMapper-win-Setup.exe from GitHub releases"), updates.Status);
        Assert.True(updates.ShowsReleases);
    }

    /// <summary>A CI build shares the installed release's settings, so it can find that release's saved answer too.</summary>
    [Fact]
    public void A_ci_build_never_looks_and_never_offers_a_release_in_its_place()
    {
        using var ci = new AppHarness("0.1.0-ci.137");
        ci.Updates.Newest = "0.5.1-alpha";
        ci.Services.Settings.Save(new AppSettings(UpdateCheckedAt: ci.Clock, UpdateFound: "0.5.1-alpha"));

        var updates = Create(ci);

        Assert.Empty(ci.Updates.Asked);
        Assert.Null(updates.Available);
        Assert.Null(updates.ActText);
        Assert.False(updates.CanUpdate);
        Assert.Null(updates.Notice);
        Assert.Equal(new Notice(Severity.Info, "CI builds skip updates"), updates.Status);
    }
}
