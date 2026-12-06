using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eden.Launcher.Core;

namespace Eden.Launcher;

public sealed partial class MainWindow : Window
{
    private DateTime _lastClickTime;
    private SavedAccount? _lastClickedAccount;
    private DateTime _lastPilotClickTime;
    private PilotReply? _lastClickedPilot;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnAccountCardDoubleTapped, handledEventsToo: true);
        DataContextChanged += (_, _) => SubscribeToViewModel();
        SubscribeToViewModel();
    }

    private void SubscribeToViewModel()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.PropertyChanged -= OnViewModelPropertyChanged;
        vm.PropertyChanged += OnViewModelPropertyChanged;

        foreach (var account in vm.Accounts)
        {
            account.PropertyChanged -= OnAccountPropertyChanged;
            account.PropertyChanged += OnAccountPropertyChanged;
        }

        // Highlight the persisted pilot for the selected account.
        RefreshPilotHighlights(vm.SelectedAccount);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.SelectedAccount))
        {
            // Unsubscribe from old account, subscribe to new account.
            if (vm.Accounts is not null)
            {
                foreach (var account in vm.Accounts)
                {
                    account.PropertyChanged -= OnAccountPropertyChanged;
                    account.PropertyChanged += OnAccountPropertyChanged;
                }
            }

            // Defer until after layout so the pilot row containers exist in the visual tree.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => RefreshPilotHighlights(vm.SelectedAccount),
                Avalonia.Threading.DispatcherPriority.Render
            );
        }
        else if (e.PropertyName == nameof(MainViewModel.Accounts))
        {
            foreach (var account in vm.Accounts)
            {
                account.PropertyChanged -= OnAccountPropertyChanged;
                account.PropertyChanged += OnAccountPropertyChanged;
            }
        }
    }

    private void OnAccountPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (
            sender is not SavedAccount account
            || DataContext is not MainViewModel vm
            || !ReferenceEquals(vm.SelectedAccount, account)
            || e.PropertyName is not (nameof(SavedAccount.DefaultPilotId) or nameof(SavedAccount.Pilots))
        )
        {
            return;
        }

        Dispatcher.UIThread.Post(() => RefreshPilotHighlights(vm.SelectedAccount), DispatcherPriority.Render);
    }

    private void RefreshPilotHighlights(SavedAccount? account)
    {
        if (account is null || DataContext is not MainViewModel)
        {
            return;
        }

        // Find all pilot row borders whose DataContext belongs to this account's pilot list.
        var pilotId = account.DefaultPilotId;
        foreach (var border in this.GetVisualDescendants().OfType<Border>())
        {
            if (border.DataContext is PilotReply pilot && account.Pilots.Contains(pilot))
            {
                border.Background =
                    pilot.PilotId == pilotId
                        ? new SolidColorBrush(Color.Parse("#1B2A30"))
                        : new SolidColorBrush(Color.Parse("Transparent"));
            }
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

    private void OpenNews(object? sender, RoutedEventArgs args)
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
        if (args.Handled)
        {
            return;
        }
        if (DataContext is not MainViewModel viewModel)
        {
            return;
        }

        // If the click originated from within a pilot row, let the pilot handler
        // deal with it (launch with that pilot preselected). Only clicks on the
        // account card itself (not on a pilot) should launch without preselection.
        var origin = args.Source as Avalonia.Controls.Control;
        while (origin != null)
        {
            if (origin.DataContext is PilotReply)
            {
                return;
            }
            origin = origin.Parent as Avalonia.Controls.Control;
        }

        // Walk up the visual tree from the clicked element to find the account card
        var element = args.Source as Avalonia.Controls.Control;
        SavedAccount? account = null;
        while (element != null)
        {
            if (element.DataContext is SavedAccount acc)
            {
                account = acc;
                break;
            }
            element = element.Parent as Avalonia.Controls.Control;
        }

        if (account == null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (_lastClickedAccount == account && (now - _lastClickTime).TotalMilliseconds < 500)
        {
            // Double click detected: launch the account without preselecting a pilot
            _lastClickedAccount = null;
            viewModel.SelectedAccount = account;
            await viewModel.LaunchWithoutPreselectionAsync();
        }
        else
        {
            _lastClickedAccount = account;
            _lastClickTime = now;
        }
    }

    private async void OnPilotSelected(object? sender, PointerPressedEventArgs args)
    {
        if (DataContext is not MainViewModel viewModel || sender is not Border pilotRow)
        {
            return;
        }

        // The Border's DataContext is the PilotReply for this row
        if (pilotRow.DataContext is not PilotReply pilot)
        {
            return;
        }

        // Walk up from the pilot row to find the parent SavedAccount (ListBoxItem or account card Border)
        SavedAccount? account = null;
        var element = pilotRow.Parent as Avalonia.Controls.Control;
        while (element != null && account == null)
        {
            if (element.DataContext is SavedAccount acc)
            {
                account = acc;
            }
            else
            {
                element = element.Parent as Avalonia.Controls.Control;
            }
        }

        if (account is not null)
        {
            var now = DateTime.UtcNow;
            if (_lastClickedPilot == pilot && (now - _lastPilotClickTime).TotalMilliseconds < 500)
            {
                // Double click detected: launch with this pilot preselected
                _lastClickedPilot = null;
                viewModel.SelectedAccount = account;
                await viewModel.LaunchWithPilotAsync(pilot.PilotId);
            }
            else
            {
                _lastClickedPilot = pilot;
                _lastPilotClickTime = now;
                account.DefaultPilotId = pilot.PilotId;
                viewModel.SelectedAccount = account;
                await viewModel.SaveSettingsAsync();
                RefreshPilotHighlights(account);
            }
            args.Handled = true;
        }
    }
}
