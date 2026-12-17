using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ApexMapper.App.Storage;
using ApexMapper.App.Tests.ViewModels;
using ApexMapper.App.ViewModels;
using ApexMapper.App.Views;
using ApexMapper.Core.Bindings;
using ApexMapper.Core.Calibration;
using ApexMapper.Core.Profiles;
using ApexMapper.Core.Sensors;
using ApexMapper.Windows.Hid;
using ApexMapper.Windows.Input;
using ApexMapper.Windows.Output;
using ApexMapper.Windows.Session;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Xunit;

namespace ApexMapper.App.Tests.Views;

/// <summary>
/// Shows the real window offscreen, over fake services, on every page in a few states and
/// in light and dark, and fails on any binding WPF could not resolve. Nothing reaches a
/// keyboard or the driver. Set APEX_SCREENSHOTS to a folder to keep an image of every page.
/// </summary>
public sealed class WindowRenderingTests
{
    private const double Scale = 1.5;

    /// <param name="Act">Runs before the window shows. It may leave the window on a page other than Home.</param>
    /// <param name="Narrow">Shown at the window's minimum width.</param>
    /// <param name="Wide">Shown as wide as a maximized window on a 1600-pixel screen.</param>
    /// <param name="Version">The app's version, when it is not the harness's.</param>
    /// <param name="Game">The game saved from an earlier run, or null for none.</param>
    /// <param name="Pages">Visit the page the scenario opened unless the change also affects other pages.</param>
    private sealed record Scenario(string Name, Action<AppHarness> Arrange, Func<MainViewModel, AppHarness, Task>? Act = null, bool Narrow = false, bool Wide = false, string? Version = null,
        string? Game = AppHarness.Game, Page[]? Pages = null);

    private const string SteamGame = @"C:\Program Files (x86)\Steam\steamapps\common\ForzaHorizon6\ForzaHorizon6.exe";

    /// <summary>W calibrated and the rest not, with Forza found.</summary>
    private static void Calibrating(AppHarness h)
    {
        h.Windows = [new GameWindow("Forza Horizon 6", AppHarness.Game, Elevation.Visible)];
        h.Services.Calibrations.Put(AppHarness.Tkl, AppHarness.Firmware, DefaultProfiles.Key.W, KeyCalibration.Create(850, 3900, 40, 16));
    }

    /// <summary>Ticks the window's timer for <paramref name="ms"/> of the harness clock.</summary>
    private static void Advance(MainViewModel main, AppHarness h, int ms)
    {
        var end = h.Now + ms;
        for (; h.Now <= end; h.Now += 50)
        {
            main.Tick();
        }
    }

    private static void Ready(AppHarness h)
    {
        h.Windows = [new GameWindow("Forza Horizon 6", AppHarness.Game, Elevation.Visible)];
        h.CalibrateForza();
    }

    private static readonly Page[] AllPages = Enum.GetValues<Page>();
    private static readonly Page[] BoardPages = [Page.Home, Page.Keyboard, Page.Calibration];
    private static readonly Page[] SetupPages = [Page.Home, Page.Settings];

    private static readonly Scenario[] Scenarios =
    [
        new("first-run", h => h.Boards.Clear(), Game: null, Pages: BoardPages),
        new("two-keyboards", h => h.Boards.Add(AppHarness.Gen3Info), Pages: BoardPages),
        new("no-game", h => h.CalibrateForza(), Game: null),
        new("ready", Ready, Pages: AllPages),
        new("ready-narrow", Ready, Narrow: true, Pages: AllPages),
        new("ready-wide", Ready, Wide: true, Pages: AllPages),
        new("steam-game", h =>
        {
            h.Windows = [new GameWindow("Forza Horizon 6", SteamGame, Elevation.Visible)];
            h.CalibrateForza();
        }, Game: SteamGame),
        new("calibrating", h =>
        {
            h.Windows = [new GameWindow("Forza Horizon 6", AppHarness.Game, Elevation.Visible)];
            h.Services.Calibrations.Put(AppHarness.Tkl, AppHarness.Firmware, DefaultProfiles.Key.W, KeyCalibration.Create(850, 4095, 40, 16));
            h.Sensor.Reading = AppHarness.Holding(16, 2400);
        }, (main, _) =>
        {
            main.Page = Page.Calibration;
            main.Tick();
            return Task.CompletedTask;
        }),
        new("calibration-early-output", h =>
        {
            h.CalibrateForza();
            h.Services.Calibrations.Put(AppHarness.Tkl, AppHarness.Firmware, DefaultProfiles.Key.W, KeyCalibration.Create(850, 4095, 40, 16));
        }, (main, h) =>
        {
            main.Page = Page.Calibration;
            main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.W).IsExpanded = true;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            return Task.CompletedTask;
        }),
        new("calibration-open", Ready, (main, h) =>
        {
            main.Page = Page.Calibration;
            main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.W).IsExpanded = true;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            return Task.CompletedTask;
        }),
        // The poller gave up with a reason while the page reads the keyboard, with W open.
        new("calibration-sensor-problem", Ready, (main, h) =>
        {
            main.Page = Page.Calibration;
            main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.W).IsExpanded = true;
            h.Sensor.Reading = null;
            h.Sensor.Problem = "Reply padding was not zero.";
            main.Tick();
            return Task.CompletedTask;
        }),
        // The keyboard's firmware changed since W was calibrated, and W is open.
        new("calibration-other-firmware", h =>
        {
            h.Windows = [new GameWindow("Forza Horizon 6", AppHarness.Game, Elevation.Visible)];
            h.Services.Calibrations.Put(AppHarness.Tkl, "4.9.1", DefaultProfiles.Key.W, KeyCalibration.Create(850, 3900, 40, 16));
        }, (main, h) =>
        {
            main.Page = Page.Calibration;
            main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.W).IsExpanded = true;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            return Task.CompletedTask;
        }),
        // S's released reading taken, so step 2 is the one to do.
        new("calibration-released", Calibrating, (main, h) =>
        {
            main.Page = Page.Calibration;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.S).SetReleased.Execute(null);
            Advance(main, h, CalibrationViewModel.ReleasedMs);
            return Task.CompletedTask;
        }, Narrow: true),
        // S saved, and A named as the key to do next.
        new("calibration-saved", Calibrating, (main, h) =>
        {
            main.Page = Page.Calibration;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            var s = main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.S);
            s.SetReleased.Execute(null);
            Advance(main, h, CalibrationViewModel.ReleasedMs);
            h.Sensor.Reading = AppHarness.Holding(s.SensorIndex!.Value, 3900);
            s.SetPressed.Execute(null);
            Advance(main, h, CalibrationViewModel.PressedMs);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            return Task.CompletedTask;
        }, Narrow: true),
        new("calibration-step", Ready, (main, h) =>
        {
            main.Page = Page.Calibration;
            var w = main.Calibration.Rows.First(r => r.Key == DefaultProfiles.Key.W);
            w.IsExpanded = true;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Tick();
            w.SetReleased.Execute(null);
            main.Tick();
            return Task.CompletedTask;
        }, Narrow: true),
        new("mapping", Ready, async (main, h) =>
        {
            await main.Status.StartAsync();
            // The game has not started yet, as the session says below.
            h.Windows = [];
            main.Game.Rescan();
            var status = new SessionStatus(SessionState.Running, null, GameRunning: false, GameHasFocus: false, GameElevation: Elevation.Visible, FallbackKeys: 1,
                SensorProblem: "The keyboard stopped answering.", KeysAwaitingRelease: false, SubmitCount: 0, HookReinstalls: 1, RestartRequired: false,
                CycleP50Ms: 1.5f, CycleP99Ms: 2.9f, KeysAtLimit: [DefaultProfiles.Key.S]);
            for (var ms = 0; ms <= StatusViewModel.AtLimitWarningMs; ms += 500)
            {
                h.Session.NextStatus = status with { SubmitCount = ms / 2 };
                main.Status.Tick(h.Now + ms);
            }
        }, Pages: AllPages),
        new("mapping-admin", Ready, async (main, h) =>
        {
            await main.Status.StartAsync();
            h.Session.NextStatus = new SessionStatus(SessionState.Running, null, GameRunning: true, GameHasFocus: true, GameElevation: Elevation.Elevated,
                FallbackKeys: 0, SensorProblem: null, KeysAwaitingRelease: false, SubmitCount: 0, HookReinstalls: 0, RestartRequired: false);
            main.Status.Tick(h.Now);
        }, Narrow: true),
        new("mapping-foreground-narrow", Ready, async (main, h) =>
        {
            await main.Status.StartAsync();
            var running = new SessionStatus(SessionState.Running, null, GameRunning: true, GameHasFocus: true, GameElevation: Elevation.Visible, FallbackKeys: 0,
                SensorProblem: null, KeysAwaitingRelease: false, SubmitCount: 0, HookReinstalls: 0, RestartRequired: false, CycleP50Ms: 1.5f, CycleP99Ms: 2.9f);
            h.Session.NextStatus = running;
            main.Status.Tick(h.Now);
            h.Session.NextStatus = running with { SubmitCount = 1000 };
            main.Status.Tick(h.Now + 1000);
        }, Narrow: true),
        new("paused", Ready, async (main, h) =>
        {
            await main.Status.StartAsync();
            // The keyboard was unplugged, which is what pauses a session.
            h.Session.Move(SessionState.Paused);
            h.Boards.Clear();
            main.Keyboard.OnKeyboards(h.Boards);
            main.Status.Tick(h.Now);
        }, Pages: AllPages),
        new("mapping-background-narrow", Ready, async (main, h) =>
        {
            await main.Status.StartAsync();
            h.Session.NextStatus = new SessionStatus(SessionState.Running, null, GameRunning: true, GameHasFocus: false, GameElevation: Elevation.Visible, FallbackKeys: 0,
                SensorProblem: null, KeysAwaitingRelease: false, SubmitCount: 0, HookReinstalls: 0, RestartRequired: false, CycleP50Ms: 1.5f, CycleP99Ms: 2.9f);
            main.Status.Tick(h.Now);
        }, Narrow: true),
        new("untested-board", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, Pages: BoardPages),
        new("untested-board-check-passed", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs);
            h.Sensor.Reading = AppHarness.Holding(16, 3000);
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs + 100);
            return Task.CompletedTask;
        }),
        new("untested-board-check-other-sensor", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs);
            h.Sensor.Reading = AppHarness.Holding(17, 3000);
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs + 100);
            return Task.CompletedTask;
        }, Narrow: true),
        new("untested-board-check-failed", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs);
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs + KeyboardViewModel.CheckTimeoutMs + 1);
            return Task.CompletedTask;
        }),
        new("untested-board-check-unreadable", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Problem = "Reply padding was not zero.";
            h.Sensor.Rejected = new CapturedReply("rejected: Reply padding was not zero.", 1, "00AB");
            main.Keyboard.Tick(h.Now + KeyboardViewModel.CheckTimeoutMs + 1);
            h.Sensor.Rejected = null;
            return Task.CompletedTask;
        }),
        new("untested-board-checking", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs);
            return Task.CompletedTask;
        }),
        new("untested-board-exported", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
            Directory.CreateDirectory(h.File("Downloads"));
            h.Dialogs.SavePath = h.File(@"Downloads\capture.json");
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Consent.Execute(null);
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs);
            h.Sensor.Reading = AppHarness.Holding(16, 3000);
            main.Keyboard.Tick(h.Now + CalibrationViewModel.SettleMs + 100);
            main.Keyboard.Export.Execute(null);
            return Task.CompletedTask;
        }, Narrow: true),
        // A capture saved before step 1: step 3 holds the one accent.
        new("untested-board-exported-first", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
            Directory.CreateDirectory(h.File("Downloads"));
            h.Dialogs.SavePath = h.File(@"Downloads\capture.json");
        }, (main, h) =>
        {
            main.Page = Page.Keyboard;
            main.Keyboard.Export.Execute(null);
            return Task.CompletedTask;
        }),
        new("untested-board-mapping", h =>
        {
            Ready(h);
            h.CalibrateForza(AppHarness.Gen3, "1.2.0");
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading("1.2.0", null, null);
            Directory.CreateDirectory(h.File("Downloads"));
            h.Dialogs.SavePath = h.File(@"Downloads\capture.json");
        }, async (main, h) =>
        {
            // An untested board maps only after consent, which also starts a check that mapping then ends.
            main.Keyboard.Consent.Execute(null);
            await main.Status.StartAsync();
            main.Keyboard.Export.Execute(null);
            main.Page = Page.Keyboard;
        }),
        new("untested-board-no-firmware", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info;
            h.FirmwareOf = _ => new FirmwareReading(null, null, "The device is busy.");
        }, Pages: BoardPages),
        new("untested-firmware", h => h.FirmwareOf = _ => new FirmwareReading("9.9.9", null, null), Pages: BoardPages),
        new("no-sensor-interface", h =>
        {
            h.Boards[0] = AppHarness.TklInfo with { HasVendorInterface = false };
            h.FirmwareOf = _ => new FirmwareReading(null, null, SensorPoller.WaitingReason);
        }, Pages: BoardPages),
        new("unsupported-board", h =>
        {
            h.Boards[0] = AppHarness.Gen3Info with { ProductId = 0x1646, Name = "Apex Pro TKL Wireless Gen 3" };
            h.FirmwareOf = _ => new FirmwareReading("3.2.1", null, null);
        }, Pages: BoardPages),
        new("driver-missing", h => h.DriverCheck = () => DriverState.Missing, Pages: SetupPages),
        new("driver-not-started", h => h.DriverCheck = () => DriverState.NotStarted, Pages: SetupPages),
        new("driver-missing-narrow", h => h.DriverCheck = () => DriverState.Missing, Narrow: true, Pages: SetupPages),
        new("mapping-stopped", h =>
        {
            Ready(h);
            h.Session.LastEnd = SessionEnd.For(EndReason.SleepOrWake);
        }),
        new("restart-required", h =>
        {
            h.CalibrateForza();
            h.Session.RestartRequired = true;
            h.Session.LastEnd = SessionEnd.For(EndReason.EngineStalled);
        }),
        new("axis-capture", _ => { }, (main, _) =>
        {
            main.Page = Page.Profile;
            main.Profile.SelectedRow = main.Profile.Rows.First(r => r.IsAxis);
            main.Profile.CaptureNegativeKey.Execute(null);
            return Task.CompletedTask;
        }, Narrow: true),
        new("custom-response", h => h.CalibrateForza(), (main, h) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Key == DefaultProfiles.Key.W);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            row.Deadzone = 0.1;
            h.Sensor.Reading = AppHarness.Holding(16, 2375);
            main.Profile.Tick();
            return Task.CompletedTask;
        }),
        new("custom-response-wide", h => h.CalibrateForza(), (main, h) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Key == DefaultProfiles.Key.W);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            row.Deadzone = 0.1;
            h.Sensor.Reading = AppHarness.Holding(16, 2375);
            main.Profile.Tick();
            return Task.CompletedTask;
        }, Wide: true),
        new("custom-stick-rate", Ready, (main, h) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Target == PadTarget.LeftStickX);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            row.Mode = AxisMode.Rate;
            row.PressRampMs = 300;
            row.ReleaseRampMs = 125;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Profile.Tick();
            return Task.CompletedTask;
        }),
        new("custom-stick-uncalibrated", _ => { }, (main, h) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Target == PadTarget.LeftStickX);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Profile.Tick();
            return Task.CompletedTask;
        }, Narrow: true),
        new("dead-zone-past-full", _ => { }, (main, _) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Key == DefaultProfiles.Key.W);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            row.Saturation = 0.4;
            row.Deadzone = 0.5;
            main.Profile.Save.Execute(null);
            return Task.CompletedTask;
        }, Narrow: true),
        new("dead-zone-past-full-speed", Ready, (main, h) =>
        {
            main.Page = Page.Profile;
            var row = main.Profile.Rows.First(r => r.Target == PadTarget.LeftStickX);
            main.Profile.SelectedRow = row;
            row.Preset = ResponsePreset.Custom;
            row.Mode = AxisMode.Rate;
            row.Saturation = row.Deadzone = 0.4;
            h.Sensor.Reading = FakeSensor.AtRest();
            main.Profile.Tick();
            return Task.CompletedTask;
        }),
        new("add-binding", _ => { }, (main, _) =>
        {
            main.Page = Page.Profile;
            main.Profile.AddAxis.Execute(null);
            return Task.CompletedTask;
        }, Narrow: true),
        new("new-profile", _ => { }, (main, _) =>
        {
            main.Page = Page.Profile;
            main.Profile.New.Execute(null);
            main.Profile.SelectedRow = main.Profile.Rows.First(r => !r.ShapesOutput);
            return Task.CompletedTask;
        }),
        new("profile-edited-while-mapping", Ready, async (main, _) =>
        {
            await main.Status.StartAsync();
            main.Page = Page.Profile;
            main.Profile.Rows.First(r => r.IsAxis).Preset = ResponsePreset.Custom;
            main.Profile.Rows.First(r => r.IsAxis).Mode = AxisMode.Rate;
            main.Profile.SelectedRow = main.Profile.Rows.First(r => r.IsAxis);
        }, Narrow: true),
        new("update-failed", h =>
        {
            Ready(h);
            h.Updates.Newest = "0.6.0";
        }, (main, h) =>
        {
            h.Updates.Fault = new IOException("Connection lost.");
            main.Setup.Updates.Act.Execute(null);
            return Task.CompletedTask;
        }, Narrow: true, Pages: SetupPages),
        new("update-available", h =>
        {
            Ready(h);
            h.Updates.Newest = "0.6.0";
        }, Pages: SetupPages),
        // Hold the download part way to show progress without announcing each percentage.
        new("update-downloading", h =>
        {
            Ready(h);
            h.Updates.Newest = "0.6.0";
        }, (main, h) =>
        {
            h.Updates.Hold = new TaskCompletionSource();
            main.Setup.Updates.Act.Execute(null);
            h.Updates.Progress!(42);
            return Task.CompletedTask;
        }, Pages: SetupPages),
        new("update-downloaded", h =>
        {
            Ready(h);
            h.Updates.Newest = "0.6.0";
        }, (main, _) =>
        {
            main.Setup.Updates.Act.Execute(null);
            return Task.CompletedTask;
        }, Pages: SetupPages),
        new("ci-build", h => h.Updates.Newest = "0.5.1-alpha", Version: "0.1.0-ci.137", Pages: [Page.Settings]),
        new("not-installed", h => h.Updates.Installed = false, Pages: [Page.Settings]),
    ];

    [Fact]
    public void Every_page_shows_without_binding_errors()
    {
        var folder = Environment.GetEnvironmentVariable("APEX_SCREENSHOTS");
        var errors = OnStaThread(() => RenderAll(folder));
        // Whole, since the collection's own message cuts each one short.
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    private static List<string> RenderAll(string? folder)
    {
        // Start control storyboards in the past so their first frame is the finished page.
        Timeline.BeginTimeProperty.OverrideMetadata(typeof(Storyboard), new PropertyMetadata(TimeSpan.FromSeconds(-1)));
        if (folder is not null)
        {
            Directory.CreateDirectory(folder);
        }
        var errors = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        // As App.xaml does it: the theme manager looks for the theme one level down.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/ApexAnalogMapper;component/Views/Resources.xaml") };
        try
        {
            // WPF shares one application per process. CI renders each theme in its own process.
            ApplicationTheme[] themes = Environment.GetEnvironmentVariable("APEX_CI_TEST_THEME") switch
            {
                "Light" => [ApplicationTheme.Light],
                "Dark" => [ApplicationTheme.Dark],
                _ => [ApplicationTheme.Light, ApplicationTheme.Dark],
            };
            foreach (var theme in themes)
            {
                ApplicationThemeManager.Apply(theme, WindowBackdropType.None, updateAccent: true);
                var window = new MainWindow
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                var width = window.Width;
                try
                {
                    foreach (var scenario in Scenarios)
                    {
                        errors.Scenario = $"{scenario.Name}, {theme}";
                        Render(scenario, theme, folder, window, width);
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            app.Shutdown();
            // Finish WPF cleanup before the STA thread exits.
            app.Dispatcher.InvokeShutdown();
        }
        return errors.Messages;
    }

    private static void Render(Scenario scenario, ApplicationTheme theme, string? folder, MainWindow window, double width)
    {
        using var h = scenario.Version is { } version ? new AppHarness(version) : new AppHarness();
        scenario.Arrange(h);
        h.Keyboards.Refresh();
        var main = new MainViewModel(h.Services, h.Workspace, new AppSettings(GamePath: scenario.Game));
        if (scenario.Act is { } act)
        {
            // Everything the fakes do completes at once, so this never waits.
            act(main, h).GetAwaiter().GetResult();
        }
        window.Width = scenario.Narrow ? window.MinWidth : scenario.Wide ? 1600 : width;
        window.Scroller.ScrollToTop();
        window.Show(main);
        foreach (var page in scenario.Pages ?? [main.Page])
        {
            main.Page = page;
            window.Column.BeginAnimation(UIElement.OpacityProperty, null);
            window.Column.RenderTransform = null;
            Settle();
            Check(window, main, $"{scenario.Name}, {page}", page);
            if (folder is not null)
            {
                SaveWindow(window, Path.Combine(folder, $"{scenario.Name}-{theme.ToString().ToLowerInvariant()}-{(int)page}-{page}.png"));
            }
            if (scenario.Name == "untested-board" && page == Page.Keyboard)
            {
                var details = Descendants<System.Windows.Controls.Expander>(window).Single(e => e.IsVisible);
                details.IsExpanded = true;
                Settle();
                Check(window, main, scenario.Name, page);
                if (folder is not null)
                {
                    SaveWindow(window, Path.Combine(folder, $"capture-details-{theme.ToString().ToLowerInvariant()}-{(int)page}-{page}.png"));
                }
                details.IsExpanded = false;
                Settle();
            }
            if ((scenario.Name, page) is ("ready", _) or ("mapping", Page.Home)
                or ("custom-response" or "custom-stick-rate" or "dead-zone-past-full" or "profile-edited-while-mapping", Page.Profile)
                or ("calibration-released", Page.Calibration) or ("untested-board", Page.Keyboard)
                or ("update-available", Page.Home or Page.Settings))
            {
                Resize(window, $"{scenario.Name}, {page}");
            }
            if (scenario.Name == "dead-zone-past-full" && page == Page.Profile)
            {
                Settle();
                var slider = Descendants<System.Windows.Controls.Slider>(window).Single(s => AutomationProperties.GetName(s) == "Dead zone");
                var before = slider.TranslatePoint(default, window);
                main.Profile.SelectedRow!.Deadzone = 0.1;
                window.UpdateLayout();
                Assert.Null(main.Profile.Message);
                Assert.Equal(before, slider.TranslatePoint(default, window));
            }
        }
    }

    /// <summary>Exercise both editor layouts and the smallest window without forcing a size the host display rejects.</summary>
    private static void Resize(MainWindow window, string where)
    {
        var original = new Size(window.Width, window.Height);
        var root = (FrameworkElement)window.Content;
        var scroller = window.Scroller;
        window.Height = window.MinHeight;
        foreach (var width in new[] { window.MinWidth, 848, 900 })
        {
            window.Width = width;
            scroller.ScrollToTop();
            Settle();
            Assert.True(scroller.ScrollableWidth == 0 && scroller.ViewportHeight > 0, $"{where}, width {width}");
            var column = window.Column;
            Assert.Equal((root.ActualWidth - column.ActualWidth) / 2, column.TranslatePoint(default, root).X, 0);
            foreach (var list in Descendants<System.Windows.Controls.ListBox>(root).Where(list => list.IsVisible))
            {
                Assert.Empty(Descendants<System.Windows.Controls.ScrollViewer>(list));
                Assert.Equal(list.Items.Count, Descendants<System.Windows.Controls.ListBoxItem>(list).Count());
            }
        }
        window.Width = original.Width;
        window.Height = original.Height;
    }

    private static void Check(MainWindow window, MainViewModel main, string where, Page page)
    {
        // The pages with live readings read the keyboard only while they show.
        Assert.True(main.Calibration.IsOpen == (page == Page.Calibration) && main.Profile.IsOpen == (page == Page.Profile), $"{where}: the wrong page reads the keyboard");
        var elements = Descendants<FrameworkElement>(window).ToArray();
        // The selected binding's buttons say which key each one changes, in text a screen reader reads too.
        if (page == Page.Profile && main.Profile.SelectedRow is { } row)
        {
            var labels = elements.OfType<Button>().Where(button => button.IsVisible).Select(button => button.Content).OfType<string>().ToList();
            Assert.Contains(row.ChangeKeyText, labels);
            Assert.True(!row.IsAxis || labels.Contains(row.ChangeNegativeKeyText), $"{where}: no button says {row.ChangeNegativeKeyText}");
            // The Default preset can't be edited, so the open binding's settings show only for Custom, and no other binding is open.
            var curves = elements.OfType<System.Windows.Controls.Slider>().Count(slider => AutomationProperties.GetName(slider) == "Curve" && slider.IsVisible);
            Assert.True(curves == (row.ShapesOutput && row.IsCustom ? 1 : 0), $"{where}: {curves} curve sliders show");
        }
        // A screen reader reads each live text by the name it gives its element: the state on Home, and the capture prompt while it shows.
        var live = elements.Where(e => !string.IsNullOrEmpty(Live.GetText(e))).ToList();
        Assert.All(live, e => Assert.Equal((Live.GetText(e), AutomationLiveSetting.Polite), (AutomationProperties.GetName(e), AutomationProperties.GetLiveSetting(e))));
        Assert.All(live.Where(e => e.IsVisible), e => Assert.Equal((Live.GetText(e), AutomationLiveSetting.Polite),
            Live.PeerFor(e, Live.GetText(e)!) is { } peer ? (peer.GetName(), peer.GetLiveSetting()) : default));
        Assert.True(page != Page.Home || live.Any(e => e.IsVisible && Live.GetText(e) == main.Status.StateText), $"{where}: the state is not live");
        Assert.True(main.Profile.Prompt is null || live.Any(e => e.IsVisible && Live.GetText(e) == main.Profile.Prompt.Title), $"{where}: the capture prompt is not live");
        foreach (var control in elements.OfType<System.Windows.Controls.ContentControl>().Where(c => c.IsVisible && c.Content is Notice))
        {
            var notice = (Notice)control.Content;
            var announcements = Descendants<FrameworkElement>(control).Where(e => e.IsVisible).Select(Live.GetText);
            Assert.Contains(notice.SpokenTitle, announcements);
            if (notice.Detail is not null)
            {
                Assert.Contains(notice.Detail, announcements);
            }
        }
        if (page == Page.Home)
        {
            foreach (var warning in main.Status.Warnings)
            {
                Assert.Contains(live, e => e.IsVisible && Live.GetText(e) == warning.Title);
                Assert.Contains(live, e => e.IsVisible && Live.GetText(e) == warning.Detail);
            }
        }
        // A button with no text of its own has a name for a screen reader.
        Assert.All(elements.OfType<Button>().Where(button => button.IsVisible && button.Content is not string), button =>
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)), $"{where}: a button has no name"));
        // A screen reader should hear the key and its state or target when the user moves through the list.
        Assert.All(elements.OfType<System.Windows.Controls.ListBoxItem>().Where(item => item.IsVisible), item =>
        {
            if (item.DataContext is BindingRowViewModel binding)
            {
                Assert.Equal(binding.Summary, AutomationProperties.GetName(item));
            }
            if (item.DataContext is CalibrationRowViewModel key)
            {
                Assert.Equal(key.Summary, AutomationProperties.GetName(item));
            }
        });
        Assert.All(elements.OfType<TitleBarButton>().Where(button => button.IsVisible), button =>
            Assert.Equal(button.ButtonType.ToString(), AutomationProperties.GetName(button)));
    }

    /// <summary>Drain layout, bindings, Loaded handlers and queued accessibility updates before reading the window.</summary>
    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject =>
        VisualTree.Descendants(root).OfType<T>();

    /// <summary>
    /// What sits above the scroll area (the title bar, and a page's header) over the whole
    /// scrolling column. Windows keeps a window no taller than the screen, so the column is
    /// drawn on its own rather than through the scroll viewer.
    /// </summary>
    private static void SaveWindow(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        var scroller = (System.Windows.Controls.ScrollViewer)window.FindName("Scroller");
        var column = (FrameworkElement)scroller.Content;
        var top = scroller.TranslatePoint(default, root).Y;
        var margin = column.Margin;
        var left = column.TranslatePoint(default, root).X - margin.Left;
        // A visual brush draws an element where its parent placed it, so the view starts at the column's offset.
        var offset = VisualTreeHelper.GetOffset(column);
        // Desired, not actual: the scroll viewer stretches the column to fill it.
        var slot = new Rect(left, top, column.ActualWidth + margin.Left + margin.Right, column.DesiredSize.Height);
        var height = slot.Bottom;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var above = new Rect(0, 0, root.ActualWidth, top);
            context.DrawRectangle((Brush)Application.Current.Resources["ApplicationBackgroundBrush"], null, new Rect(0, 0, root.ActualWidth, height));
            context.DrawRectangle(new VisualBrush(root) { Viewbox = above, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None }, null, above);
            var view = new Rect(offset.X - margin.Left, offset.Y - margin.Top, slot.Width, slot.Height);
            context.DrawRectangle(new VisualBrush(column) { Viewbox = view, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None }, null, slot);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * Scale), (int)Math.Ceiling(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        Save(bitmap, path);
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static T OnStaThread<T>(Func<T> work)
    {
        T? result = default;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result!;
    }

    /// <summary>Binding errors and warnings WPF reports while the window shows.</summary>
    private sealed class BindingErrors : TraceListener
    {
        public string Scenario { get; set; } = "";

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Messages.Add($"{Scenario}: {message}");
            }
        }
    }
}
