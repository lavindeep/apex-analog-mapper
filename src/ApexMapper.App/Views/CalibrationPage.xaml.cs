using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ApexMapper.App.ViewModels;

namespace ApexMapper.App.Views;

/// <summary>
/// Ignore key presses during a reading, including repeats until the key comes up.
/// Raw Input still sees the key, but it cannot activate the next button or scroll the page.
/// </summary>
public partial class CalibrationPage : UserControl
{
    private readonly HashSet<Key> _ignored = [];
    private CalibrationRowViewModel? _running;

    public CalibrationPage()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (DataContext is CalibrationViewModel { IsBusy: true } && e.Key != Key.System)
            {
                _ignored.Add(e.Key);
            }
            e.Handled |= _ignored.Contains(e.Key);
        };
        PreviewKeyUp += (_, e) => e.Handled |= _ignored.Remove(e.Key);
        IsVisibleChanged += (_, _) => _ignored.Clear();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is CalibrationViewModel old)
            {
                old.PropertyChanged -= OnViewModelChanged;
            }
            if (e.NewValue is CalibrationViewModel now)
            {
                now.PropertyChanged += OnViewModelChanged;
            }
        };
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        VisualTree.ArrangeEditor(e.NewSize.Width, ListPanel, Keys);

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (Editor.DataContext is CalibrationRowViewModel { NextKey: { } next })
        {
            next.IsExpanded = true;
            Keys.ScrollIntoView(next);
            Keys.Focus();
        }
    }

    private void OnAgain(object sender, RoutedEventArgs e)
    {
        if (Editor.DataContext is CalibrationRowViewModel row)
        {
            row.IsSaved = false;
            row.Message = null;
            Keys.Focus();
        }
    }

    // Keep the instruction visible as the action changes. Only move focus back to
    // a button if the user hasn't moved away from the step in the meantime.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CalibrationViewModel.ActiveRow) || sender is not CalibrationViewModel calibration)
        {
            return;
        }
        var started = calibration.ActiveRow;
        var ended = started is null ? _running : null;
        _running = started;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsVisible)
            {
                return;
            }
            if (started is not null)
            {
                StepMessage.BringIntoView();
                if (Keyboard.FocusedElement is not UIElement { IsVisible: true, IsEnabled: true })
                {
                    StepMessage.Focus();
                }
            }
            else if (ended is not null && (StepMessage.IsKeyboardFocusWithin || Keyboard.FocusedElement is not UIElement { IsVisible: true, IsEnabled: true }))
            {
                UIElement next = ended.NextStep switch
                {
                    CalibrationStep.Pressed => PressedButton,
                    CalibrationStep.Learn => Learn.IsVisible ? Learn : FindAgain,
                    _ when ended.IsSaved => Next.IsVisible ? Next : Again,
                    _ => ReleasedButton,
                };
                _ = next.Focus() || Keys.Focus();
            }
        });
    }
}
