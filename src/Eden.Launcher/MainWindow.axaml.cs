using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Eden.Launcher.Core;

namespace Eden.Launcher;

public sealed partial class MainWindow : Window
{
    private SavedAccount? _lastClickedAccount;
    private long? _lastClickedPilotId;
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        };
        Activated += (_, _) => RefreshPortraits();
        Closed += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
        };
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.RunningCount))
        {
            RefreshPortraits();
        }
    }

    private void RefreshPortraits()
    {
        foreach (var portrait in this.GetVisualDescendants().OfType<PilotPortrait>())
        {
            portrait.Refresh();
        }
    }

    private void DragWindow(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(args);
        }
    }

    private void Minimize(object? sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;

    private void Maximize(object? sender, RoutedEventArgs args) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow(object? sender, RoutedEventArgs args) => Close();

    private void OpenHome(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.ShowAccountDialog = false;
            viewModel.ShowSettings = false;
        }
    }

    private void OpenSupport(object? sender, RoutedEventArgs args) =>
        Process.Start(new ProcessStartInfo("https://github.com/CJ-SPT/Eden/issues") { UseShellExecute = true });

    private async void OpenWorldSetup(object? sender, RoutedEventArgs args) =>
        await OpenAdministrationLinkAsync((DataContext as MainViewModel)?.WorldSetupUri);

    private async void OpenAdministration(object? sender, RoutedEventArgs args) =>
        await OpenAdministrationLinkAsync((DataContext as MainViewModel)?.AdministrationUri);

    private async Task OpenAdministrationLinkAsync(Uri? address)
    {
        if (address is not null && DataContext is MainViewModel viewModel && !await Launcher.LaunchUriAsync(address))
        {
            viewModel.Status = "Open this address in your browser: " + address.AbsoluteUri;
        }
    }

    private async void BrowseCertificateAuthority(object? sender, RoutedEventArgs args)
    {
        var result = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Choose the server's CA certificate",
                FileTypeFilter = [new("Certificates") { Patterns = ["*.cer", "*.crt", "*.der", "*.pem"] }, FilePickerFileTypes.All],
            }
        );
        if (DataContext is MainViewModel viewModel && result.Count == 1 && result[0].TryGetLocalPath() is { } path)
        {
            viewModel.CertificateAuthorityPath = path;
        }
    }

    private async void BrowseClient(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainViewModel viewModel && await PickFolderAsync("Choose Eden client folder") is { } path)
        {
            viewModel.ClientRoot = path;
        }
    }

    private async void BrowseLogLite(object? sender, RoutedEventArgs args)
    {
        var result = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Choose LogLite.exe",
                FileTypeFilter = [new("Windows executables") { Patterns = ["*.exe"] }],
            }
        );
        if (DataContext is MainViewModel viewModel && result.Count == 1 && result[0].TryGetLocalPath() is { } path)
        {
            viewModel.LogLitePath = path;
        }
    }

    private async void BrowseSource(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainViewModel viewModel && await PickFolderAsync("Choose original EVE installation") is { } path)
        {
            viewModel.SourceRoot = path;
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return result.Count == 1 ? result[0].TryGetLocalPath() : null;
    }

    private async void OnAccountCardDoubleTapped(object? sender, PointerPressedEventArgs args)
    {
        if (
            _viewModel is not { } viewModel
            || sender is not Border { DataContext: SavedAccount account } card
            || !args.GetCurrentPoint(card).Properties.IsLeftButtonPressed
        )
        {
            return;
        }

        bool doubleClick = args.ClickCount == 2 && ReferenceEquals(_lastClickedAccount, account) && _lastClickedPilotId is null;
        _lastClickedAccount = account;
        _lastClickedPilotId = null;
        if (doubleClick && ReferenceEquals(viewModel.SelectedAccount, account) && viewModel.CanPlay)
        {
            args.Handled = true;
            await viewModel.LaunchWithoutPreselectionAsync();
        }
    }

    private async void OnPilotSelected(object? sender, PointerPressedEventArgs args)
    {
        if (
            _viewModel is not { } viewModel
            || sender is not Border { DataContext: PilotReply pilot } row
            || FindCardAccount(row) is not { } account
            || !args.GetCurrentPoint(row).Properties.IsLeftButtonPressed
        )
        {
            return;
        }

        args.Handled = true;
        bool doubleClick = args.ClickCount == 2 && ReferenceEquals(_lastClickedAccount, account) && _lastClickedPilotId == pilot.PilotId;
        _lastClickedAccount = account;
        _lastClickedPilotId = pilot.PilotId;
        if (doubleClick && ReferenceEquals(viewModel.SelectedAccount, account) && viewModel.CanPlay)
        {
            await viewModel.LaunchWithPilotAsync(pilot.PilotId);
        }
        else
        {
            account.DefaultPilotId = pilot.PilotId;
            if (ReferenceEquals(viewModel.SelectedAccount, account))
            {
                await viewModel.SaveSettingsAsync();
            }
            else
            {
                // Account selection saves the new pilot preference when it accepts the session.
                viewModel.SelectedAccount = account;
            }
        }
    }

    private static SavedAccount? FindCardAccount(Control control) =>
        control.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext as SavedAccount;
}
