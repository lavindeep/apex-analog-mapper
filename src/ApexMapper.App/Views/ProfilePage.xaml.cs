using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ApexMapper.App.ViewModels;

namespace ApexMapper.App.Views;

public partial class ProfilePage : UserControl
{
    public ProfilePage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ProfileViewModel old)
            {
                old.PropertyChanged -= OnViewModelChanged;
            }
            if (e.NewValue is ProfileViewModel now)
            {
                now.PropertyChanged += OnViewModelChanged;
            }
        };
    }

    // Leave room for the slider labels and values even at the minimum window width.
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 784;
        DockPanel.SetDock(ListPanel, stacked ? Dock.Top : Dock.Left);
        ListPanel.Width = stacked ? double.NaN : 328;
        ListPanel.Margin = stacked ? new Thickness(0, 0, 0, 16) : new Thickness(0, 0, 16, 0);
        Bindings.MaxHeight = stacked ? 160 : 560;
    }

    // Capture disables the editor. Removing the last binding hides its button.
    private void KeepFocus() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (!IsVisible || Keyboard.FocusedElement is UIElement { IsVisible: true, IsEnabled: true })
        {
            return;
        }
        _ = CancelButton.Focus() || Bindings.Focus() || AddKeyButton.Focus() || AddAxisButton.Focus();
    });

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsVisible || sender is not ProfileViewModel profile)
        {
            return;
        }
        if (e.PropertyName is nameof(ProfileViewModel.SelectedRow) or nameof(ProfileViewModel.IsCapturing))
        {
            KeepFocus();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (profile.IsCapturing)
                {
                    CapturePanel.BringIntoView();
                }
                else if (profile.SelectedRow is { } row)
                {
                    Bindings.ScrollIntoView(row);
                    Editor.BringIntoView(new Rect(0, 0, Editor.ActualWidth, Math.Min(240, Editor.ActualHeight)));
                }
            });
        }
    }
}
