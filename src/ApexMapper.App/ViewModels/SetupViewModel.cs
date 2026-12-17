using ApexMapper.App.Model;
using ApexMapper.App.Mvvm;
using ApexMapper.App.Storage;
using ApexMapper.Windows.Output;

namespace ApexMapper.App.ViewModels;

/// <summary>
/// The Settings page: whether the ViGEmBus driver is installed and running, with a button
/// to its official release page when it is missing, checked again whenever the window
/// comes back to the front. The app never downloads or runs the installer (O11). The
/// page also holds the app's own updates and the data folder.
/// </summary>
public sealed class SetupViewModel : ObservableObject
{
    public const string DriverPage = "https://github.com/nefarius/ViGEmBus/releases";
    public const string DriverVersion = "1.22.0";

    private readonly AppServices _services;
    private readonly Workspace _workspace;
    private DriverState _driver;

    public SetupViewModel(AppServices services, Workspace workspace, AppSettings settings)
    {
        _services = services;
        _workspace = workspace;
        Updates = new UpdatesViewModel(services, workspace, settings);
        OpenDriverPage = new Command(() => _services.Open(DriverPage));
        OpenDataFolder = new Command(() => _services.Open(_services.DataFolder));
        Recheck();
    }

    public Notice DriverStatus => _driver switch
    {
        DriverState.Running => new(Severity.Success, "ViGEmBus is running"),
        DriverState.NotStarted => new(Severity.Warning, "ViGEmBus is installed but stopped", "Restart your PC to start it"),
        DriverState.Missing => new(Severity.Error, "ViGEmBus is missing", $"Install version {DriverVersion}"),
        _ => new(Severity.Warning, "ViGEmBus status unknown", "Press Start to check"),
    };

    public bool DriverMissing => _driver == DriverState.Missing;

    public string Summary => _driver switch
    {
        DriverState.Missing => "Settings. Controller driver missing.",
        DriverState.NotStarted => "Settings. Controller driver stopped.",
        _ => "Settings",
    };

    public UpdatesViewModel Updates { get; }

    public bool DriverReady => _driver == DriverState.Running;

    public Command OpenDriverPage { get; }

    public Command OpenDataFolder { get; }

    /// <summary>Asks the service manager again; the window calls this when it is activated.</summary>
    public void Recheck()
    {
        DriverState state;
        try
        {
            state = _services.DriverState();
        }
        catch (Exception e)
        {
            _services.Log("Driver check failed: " + e.Message);
            state = DriverState.Unknown;
        }
        if (Set(ref _driver, state, nameof(DriverStatus)))
        {
            Raise(nameof(DriverMissing));
            Raise(nameof(DriverReady));
            Raise(nameof(Summary));
        }
        _workspace.Driver = state;
    }
}
