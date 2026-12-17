using ApexMapper.App.Storage;
using ApexMapper.App.ViewModels;
using ApexMapper.Windows.Output;
using Xunit;

namespace ApexMapper.App.Tests.ViewModels;

public sealed class SetupViewModelTests : IDisposable
{
    private readonly AppHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void A_missing_driver_offers_its_release_page_until_it_is_installed()
    {
        _h.DriverCheck = () => DriverState.Missing;
        var setup = new SetupViewModel(_h.Services, _h.Workspace, new AppSettings());

        Assert.Equal("Settings. Controller driver missing.", setup.Summary);
        Assert.Equal(DriverState.Missing, _h.Workspace.Driver);
        Assert.True(setup.DriverMissing);
        Assert.Contains(SetupViewModel.DriverVersion, setup.DriverStatus.Detail);
        setup.OpenDriverPage.Execute(null);
        Assert.Equal([SetupViewModel.DriverPage], _h.Opened);

        _h.DriverCheck = () => DriverState.NotStarted;
        setup.Recheck();
        Assert.False(setup.DriverMissing);
        Assert.False(setup.DriverReady);
        Assert.Contains("Restart your PC", setup.DriverStatus.Detail);

        _h.DriverCheck = () => DriverState.Running;
        setup.Recheck();
        Assert.True(setup.DriverReady);
        Assert.Equal("Settings", setup.Summary);
        Assert.Equal(DriverState.Running, _h.Workspace.Driver);
    }

    [Fact]
    public void A_driver_check_that_throws_reads_as_unknown()
    {
        _h.DriverCheck = () => throw new InvalidOperationException("The service manager is not available.");

        var setup = new SetupViewModel(_h.Services, _h.Workspace, new AppSettings());

        Assert.False(setup.DriverMissing);
        Assert.False(setup.DriverReady);
        Assert.StartsWith("ViGEmBus status unknown", setup.DriverStatus.Title);
    }
}
