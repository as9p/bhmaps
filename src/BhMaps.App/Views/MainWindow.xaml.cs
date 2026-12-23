using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BhMaps.App.ViewModels;
using BhMaps.App.ViewModels.Pages;

namespace BhMaps.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += OnStateChanged;
    }

    /// <summary>3.9: a maximized chromeless window hangs its resize border off every screen edge, so the
    /// content is padded in by that much. The caption buttons follow the state themselves.</summary>
    private void OnStateChanged(object? sender, EventArgs e) =>
        RootGrid.Margin =
            WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        if (DataContext is MainViewModel vm)
        {
            // A first run, or a game that updated since the last run, reads the game's data before the first
            // scan rather than after it (3.0): the read ends in the scan it needs, so the window's first page is
            // the real one instead of an empty grid that fills in a moment later. With the data current the scan
            // runs alone.
            if (vm.Services.LevelData.IsStale())
            {
                await vm.RefreshGameDataIfStaleAsync();
            }
            else
            {
                await vm.RescanAsync();
            }
        }
    }

    /// <summary>A write that is running is finished first: the process ending under it would leave a file in the game
    /// cut off halfway.</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.AskToClose())
        {
            return;
        }

        e.Cancel = true;
        vm.PropertyChanged -= OnBusyChanged;
        vm.PropertyChanged += OnBusyChanged;
    }

    private void OnBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CanCloseNow) && sender is MainViewModel { CanCloseNow: true } vm)
        {
            // Behind whatever the write's caller does next, such as the list of files that could not be written.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => CloseAfterWrite(vm));
        }
    }

    private void CloseAfterWrite(MainViewModel vm)
    {
        if (!vm.CanCloseNow || !vm.CloseWhenDone)
        {
            return;
        }

        vm.PropertyChanged -= OnBusyChanged;
        if (OwnedWindows.Count > 0 || vm.Status.Kind is StatusKind.Error)
        {
            vm.StayOpen();
            return;
        }

        Close();
    }

    /// <summary>App.xaml.cs adds its own Closed handler to shut the application down; both run.</summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        if (DataContext is MainViewModel vm)
        {
            vm.Shutdown();
        }
    }

    /// <summary>Spec 2.1: Ctrl+K reaches the Maps search box from any tab. Navigation is a command, but focus is
    /// not: the page's view does not exist until the ContentControl has built it, so the focus call is queued
    /// behind that at Input priority.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control || DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.NavigateMapsCommand.Execute(null);
        e.Handled = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                if (FindByTag(PageHost, "SearchBox") is TextBox box)
                {
                    box.Focus();
                    box.SelectAll();
                }
            });
    }

    /// <summary>The page's search box, by its Tag, through the visual tree: the page is a DataTemplate's content,
    /// so the window's own name scope cannot see it, and the box cannot carry an x:Name at all, because it sits
    /// inside the PageHeader user control's own name scope.</summary>
    private static FrameworkElement? FindByTag(DependencyObject root, string tag)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && Equals(element.Tag, tag))
            {
                return element;
            }

            if (FindByTag(child, tag) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
