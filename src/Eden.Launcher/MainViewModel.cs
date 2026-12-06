using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Eden.Launcher.Core;

namespace Eden.Launcher;

public partial class MainViewModel : ObservableObject
{
    private const int SessionRefreshLeadSeconds = 30;
    private readonly ISettingsStore _settings;
    private readonly ICredentialStore _credentials;
    private readonly IClientInstallation _installation;
    private readonly IClientLauncher _launcher;
    private readonly Func<string, string?, ILauncherApiClient> _apiFactory;
    private readonly ClientBuild _build;
    private SessionReply? _session;
    private CancellationTokenSource? _operation;
    private bool _loading;
    private bool _updatingProfile;
    private string? _sessionAddress;
    private string? _connectedServerId;
    private string? _gameAddress;
    private Timer? _runningStateMonitor;
    private readonly List<SavedAccount> _savedAccounts = [];
    private readonly Dictionary<string, SessionReply> _sessions = [];
    private bool _selectingAccount;
    private bool _switchingAccount;
    private CancellationTokenSource? _accountSelectionChanged;
    private SavedAccount? _accountBeforeAdd;

    public ObservableCollection<ServerProfile> Servers { get; } = [];
    public ObservableCollection<SavedAccount> Accounts { get; } = [];

    [ObservableProperty]
    private SavedAccount? _selectedAccount;

    [ObservableProperty]
    private bool _showSettings;

    [ObservableProperty]
    private bool _showAccountDialog;
    public bool HasAccounts => Accounts.Count > 0;
    public bool HasSelectedAccount => SelectedAccount is not null;
    public string SignOutLabel => IsSignedIn ? "Sign out" : "Remove account";
    public string SelectedAccountName => SelectedAccount?.UserName ?? (IsSignedIn ? UserName : "Your universe awaits");
    public string ReadyStatus => ClientReady ? "Ready to launch" : "Client setup required";

    [ObservableProperty]
    private ServerProfile? _selectedServer;

    [ObservableProperty]
    private string _serverName = "Eden Local";

    [ObservableProperty]
    private string _apiAddress = "http://127.0.0.1:26002";

    [ObservableProperty]
    private string _certificateAuthorityPath = "";

    [ObservableProperty]
    private string _clientRoot = "";

    [ObservableProperty]
    private string? _portraitCacheDirectory;

    [ObservableProperty]
    private bool _runLogLite;

    [ObservableProperty]
    private string _logLitePath = "";

    private LogLiteOptions? SelectedLogLiteOptions => RunLogLite ? new(LogLitePath.Trim()) : null;

    [ObservableProperty]
    private string _winePrefix = "";

    [ObservableProperty]
    private string _sourceRoot = "";

    [ObservableProperty]
    private string _userName = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _confirmPassword = "";

    [ObservableProperty]
    private string _developerCode = "";

    [ObservableProperty]
    private bool _developerAccount;

    [ObservableProperty]
    private bool _rememberMe = true;

    [ObservableProperty]
    private bool _createAccount;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isSignedIn;

    [ObservableProperty]
    private bool _clientReady;

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    private string _status = "Choose your server and client to begin.";

    [ObservableProperty]
    private string _connectionStatus = "NOT CONNECTED";

    [ObservableProperty]
    private string _accountStatus = "Sign in to your Eden account";

    [ObservableProperty]
    private string _clientStatus = "Choose a prepared client, or make a new copy below.";

    [ObservableProperty]
    private double _preparationPercent;

    [ObservableProperty]
    private int _runningCount;
    public bool CanPlay => !IsBusy && WorldReady && IsSignedIn && ClientReady;
    public bool CanWork => !IsBusy;
    public bool CanSelectAccount => !IsBusy || _switchingAccount;
    public bool CanEditAccount => CanOpenAccount && !IsSignedIn;
    public bool ShowConfirmation => CreateAccount && !IsSignedIn;
    public bool ShowDeveloperCode => CreateAccount && DeveloperAccount && !IsSignedIn;
    public string AccountAction => CreateAccount ? "Create account" : "Sign in";
    public string PlayLabel =>
        IsBusy ? "PLEASE WAIT"
        : WorldUnavailable ? "CHECK WORLD STATUS"
        : !IsConnected ? "CONNECT"
        : !IsSignedIn ? "ADD ACCOUNT"
        : !ClientReady ? "SET UP CLIENT"
        : "PLAY";

    public MainViewModel(
        ISettingsStore settings,
        ICredentialStore credentials,
        IClientInstallation installation,
        IClientLauncher launcher,
        Func<string, string?, ILauncherApiClient>? apiFactory = null,
        ClientBuild? clientBuild = null
    )
    {
        _settings = settings;
        _credentials = credentials;
        _installation = installation;
        _launcher = launcher;
        _apiFactory = apiFactory ?? ((address, authority) => new LauncherApiClient(address, certificateAuthorityPath: authority));
        _build = clientBuild ?? new ClientBuild();
        _launcher.Changed += () => Dispatcher.UIThread.Post(UpdateRunningState);
        _runningStateMonitor = new Timer(_ => Dispatcher.UIThread.Post(UpdateRunningState), null, Timeout.Infinite, Timeout.Infinite);
    }

    public async Task InitializeAsync()
    {
        await RunAsync(async cancellation =>
        {
            _loading = true;
            try
            {
                var settings = await _settings.LoadAsync();
                _savedAccounts.AddRange(settings.Accounts ?? []);
                _savedGroups.AddRange(settings.Groups ?? []);
                foreach (var server in settings.Servers)
                {
                    Servers.Add(server);
                }
                SelectedServer = Servers.FirstOrDefault(server => server.Id == settings.SelectedServerId) ?? Servers[0];
            }
            finally
            {
                _loading = false;
            }
            await ConnectAndRestoreAsync(cancellation);
        });
    }

    partial void OnSelectedServerChanged(ServerProfile? value)
    {
        if (value is null || _updatingProfile)
        {
            return;
        }
        ClearCertificateDownload();
        _loading = true;
        ServerName = value.Name;
        ApiAddress = value.ApiAddress;
        CertificateAuthorityPath = value.CertificateAuthorityPath ?? "";
        ClientRoot = value.ClientRoot;
        RunLogLite = value.RunLogLite;
        LogLitePath = value.LogLitePath ?? "";
        WinePrefix = new WinePrefixResolver(value.ClientRoot).Resolve() ?? "";
        UserName = value.UserName;
        _loading = false;
        ResetConnection();
        Accounts.Clear();
        foreach (
            var account in _savedAccounts
                .Where(account => account.ServerProfileId == value.Id)
                .OrderBy(account => account.UserName, StringComparer.OrdinalIgnoreCase)
        )
        {
            Accounts.Add(account);
        }
        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(ShowFirstAccountHint));
        LoadGroups();
        UpdateRunningState();
        ClientReady = false;
        if (!_loading)
        {
            Status = "Connect to this server to continue.";
        }
    }

    partial void OnApiAddressChanged(string value)
    {
        if (!_loading)
        {
            ClearCertificateDownload();
            ResetConnection();
        }
    }

    partial void OnCertificateAuthorityPathChanged(string value)
    {
        if (!_loading)
        {
            ClearCertificateDownload();
            ResetConnection();
        }
    }

    partial void OnClientRootChanged(string value)
    {
        ClientReady = false;
        ClientStatus = "Select Use this client to verify this folder.";

        WinePrefix = new WinePrefixResolver(value).Resolve() ?? "";
        UpdatePortraitCache();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanWork));
        OnPropertyChanged(nameof(CanSelectAccount));
        OnPropertyChanged(nameof(CanOpenAccount));
        OnPropertyChanged(nameof(CanEditAccount));
        OnPropertyChanged(nameof(PlayLabel));
        NewGroupCommand.NotifyCanExecuteChanged();
        SaveGroupCommand.NotifyCanExecuteChanged();
        OpenAccountCommand.NotifyCanExecuteChanged();
        RefreshPlay();
    }

    partial void OnIsConnectedChanged(bool value) => RefreshPlay();

    partial void OnClientReadyChanged(bool value) => RefreshPlay();

    partial void OnIsSignedInChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditAccount));
        OnPropertyChanged(nameof(ShowConfirmation));
        OnPropertyChanged(nameof(ShowDeveloperCode));
        OnPropertyChanged(nameof(SelectedAccountName));
        OnPropertyChanged(nameof(SignOutLabel));
        RefreshPlay();
    }

    partial void OnCreateAccountChanged(bool value)
    {
        OnPropertyChanged(nameof(AccountAction));
        OnPropertyChanged(nameof(ShowConfirmation));
        OnPropertyChanged(nameof(ShowDeveloperCode));
    }

    partial void OnDeveloperAccountChanged(bool value) => OnPropertyChanged(nameof(ShowDeveloperCode));

    private void RefreshPlay()
    {
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(PlayLabel));
        OnPropertyChanged(nameof(ReadyStatus));
        PlayCommand.NotifyCanExecuteChanged();
        RefreshGroups();
    }

    partial void OnSelectedAccountChanged(SavedAccount? value)
    {
        OnPropertyChanged(nameof(HasSelectedAccount));
        OnPropertyChanged(nameof(SelectedAccountName));
        if (_selectingAccount)
        {
            return;
        }
        if (_switchingAccount)
        {
            _accountSelectionChanged?.Cancel();
        }
        else if (value is not null && !IsBusy)
        {
            _ = SwitchAccountAsync();
        }
    }

    private async Task SwitchAccountAsync()
    {
        _switchingAccount = true;
        try
        {
            await RunAsync(async cancellation =>
            {
                while (SelectedAccount is { } account)
                {
                    using var changed = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    _accountSelectionChanged = changed;
                    try
                    {
                        await SelectAccountAsync(account, cancellation, changed.Token);
                        if (ReferenceEquals(SelectedAccount, account) || !changed.IsCancellationRequested)
                        {
                            return;
                        }
                    }
                    catch (Exception error)
                        when (changed.IsCancellationRequested
                            && !cancellation.IsCancellationRequested
                            && (error is OperationCanceledException || IsOperationError(error))
                        )
                    {
                        // Another account was selected while this one was waiting for the server.
                    }
                    finally
                    {
                        _accountSelectionChanged = null;
                    }
                }
            });
        }
        finally
        {
            _switchingAccount = false;
        }
    }

    private async Task SelectAccountAsync(SavedAccount account, CancellationToken operation, CancellationToken selection)
    {
        CancelPilotLoad();
        _session = null;
        _sessionAddress = null;
        IsSignedIn = false;
        UserName = account.UserName;
        CreateAccount = false;
        Password = "";
        ShowAccountDialog = false;
        if (!IsConnected)
        {
            await ConnectCoreAsync(operation);
        }
        selection.ThrowIfCancellationRequested();
        if (!WorldReady)
        {
            return;
        }
        string address = ApiAddress;
        string key = address + "\n" + account.AccountId;
        if (
            _sessions.TryGetValue(key, out var cached)
            && cached.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + SessionRefreshLeadSeconds
        )
        {
            await AcceptSessionAsync(cached);
            return;
        }

        try
        {
            var session = await RefreshRememberedSessionAsync(address, account.UserName, account.AccountId, selection);
            selection.ThrowIfCancellationRequested();
            if (session is not null)
            {
                await AcceptSessionAsync(session);
                return;
            }
        }
        catch (LauncherApiException error) when (error.Code == "unauthorized")
        {
            selection.ThrowIfCancellationRequested();
            Status = "Your remembered sign-in expired. Sign in again.";
        }
        ShowSignIn(account.UserName);
    }

    [RelayCommand]
    private void OpenSettings() => ShowSettings = true;

    [RelayCommand]
    private void CloseSettings() => ShowSettings = false;

    [RelayCommand(CanExecute = nameof(CanOpenAccount))]
    private void OpenAccount()
    {
        if (!CanOpenAccount)
        {
            return;
        }
        _accountBeforeAdd = IsSignedIn ? SelectedAccount : null;
        _session = null;
        IsSignedIn = false;
        UserName = "";
        AccountStatus = "Add an Eden account";
        ShowAccountDialog = true;
    }

    [RelayCommand]
    private void CloseAccount()
    {
        ShowAccountDialog = false;
        var account = _accountBeforeAdd;
        _accountBeforeAdd = null;
        if (!IsSignedIn && account is not null && SelectedAccount == account)
        {
            _ = SwitchAccountAsync();
        }
    }

    [RelayCommand]
    private async Task PrimaryActionAsync()
    {
        if (IsBusy)
        {
            return;
        }
        if (!WorldReady)
        {
            await ConnectAsync();
            if (WorldReady && !IsSignedIn)
            {
                OpenAccount();
            }
            return;
        }
        if (!IsSignedIn)
        {
            OpenAccount();
            return;
        }
        if (!ClientReady)
        {
            ShowSettings = true;
            return;
        }
        await PlayAsync();
    }

    private void ResetConnection()
    {
        CancelPilotLoad();
        ServerWorldStatus = null;
        WorldSetupUri = null;
        AdministrationUri = null;
        _session = null;
        _sessionAddress = null;
        _connectedServerId = null;
        _gameAddress = null;
        UpdatePortraitCache();
        IsConnected = false;
        IsSignedIn = false;
        ShowAccountDialog = false;
        _accountBeforeAdd = null;
        CreateAccount = false;
        Password = "";
        ConfirmPassword = "";
        DeveloperCode = "";
        ConnectionStatus = "NOT CONNECTED";
        AccountStatus = "Sign in to your Eden account";
        StopRunningStateMonitor();
    }

    [RelayCommand]
    private Task ConnectAsync() => RunAsync(ConnectAndRestoreAsync);

    private async Task ConnectAndRestoreAsync(CancellationToken cancellation)
    {
        await ConnectCoreAsync(cancellation);
        if (!WorldReady)
        {
            return;
        }
        if (!ClientReady && !string.IsNullOrWhiteSpace(ClientRoot))
        {
            await ValidateClientCoreAsync(cancellation);
        }
        await RestoreRememberedSessionAsync(cancellation);
    }

    private async Task ConnectCoreAsync(CancellationToken cancellation)
    {
        using var api = _apiFactory(ApiAddress, CertificateAuthorityPath.Trim());
        SetConnected(await api.ServerAsync(cancellation));
        await SaveCoreAsync();
    }

    private void SetConnected(ServerReply server)
    {
        _connectedServerId = server.ServerId;
        _gameAddress = server.WorldStatus == WorldStatus.Ready ? server.GameAddress : null;
        UpdatePortraitCache();
        IsConnected = true;
        if (server.WorldStatus != WorldStatus.Ready)
        {
            WaitForWorld(server.WorldStatus ?? WorldStatus.Starting, server.SetupUri(ApiAddress));
            return;
        }
        ServerWorldStatus = WorldStatus.Ready;
        WorldSetupUri = null;
        AdministrationUri = server.AdministrationUri(ApiAddress);
        ConnectionStatus = "CONNECTED · " + server.Name;
        Status = IsSignedIn ? "Connected. Your account is ready." : "Connected. Sign in or create an account.";
        Dispatcher.UIThread.Post(UpdateRunningState);
        StartRunningStateMonitor();
    }

    private void UpdateRunningState()
    {
        var selected = SelectedAccount;
        bool selectedWasRunning = selected?.IsRunning == true;
        foreach (SavedAccount account in Accounts)
        {
            account.IsRunning = _connectedServerId is not null && _launcher.IsRunning(_connectedServerId, account.AccountId);
        }
        RunningCount = _launcher.RunningCount;
        if (selectedWasRunning && selected is { IsRunning: false } && WorldReady && _session?.AccountId == selected.AccountId)
        {
            StartPilotLoad(selected, _session.AccessToken);
        }
    }

    private void UpdatePortraitCache() => PortraitCacheDirectory = ClientPortraitCache.Resolve(ClientRoot, _gameAddress, WinePrefix);

    private void StartRunningStateMonitor()
    {
        _runningStateMonitor?.Change(TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    private void StopRunningStateMonitor()
    {
        _runningStateMonitor?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    [RelayCommand]
    private Task SaveServerAsync() =>
        RunAsync(async _ =>
        {
            LauncherApiClient.ParseEndpoint(ApiAddress);
            if (!string.IsNullOrWhiteSpace(CertificateAuthorityPath))
            {
                TlsTrust.FromCertificateFile(CertificateAuthorityPath.Trim());
            }
            await SaveCoreAsync();
            Status = "Server profile saved.";
        });

    [RelayCommand]
    private void AddServer()
    {
        if (IsBusy)
        {
            return;
        }
        var profile = new ServerProfile { Name = "New server" };
        Servers.Add(profile);
        SelectedServer = profile;
    }

    private async Task SaveCoreAsync(string? verifiedAuthorityPath = null)
    {
        if (SelectedServer is null)
        {
            return;
        }
        var profile = SelectedServer with
        {
            Name = ServerName.Trim(),
            ApiAddress = ApiAddress.Trim().TrimEnd('/'),
            CertificateAuthorityPath =
                verifiedAuthorityPath ?? (string.IsNullOrWhiteSpace(CertificateAuthorityPath) ? null : CertificateAuthorityPath.Trim()),
            ClientRoot = ClientRoot.Trim(),
            RunLogLite = RunLogLite,
            LogLitePath = string.IsNullOrWhiteSpace(LogLitePath) ? null : LogLitePath.Trim(),
            UserName = UserName.Trim(),
        };
        await SaveSettingsAsync(profile, _savedAccounts.ToArray());
    }

    /// <summary>
    /// Saves all launcher settings including per-account default pilot selections.
    /// Called when a pilot is selected so the choice persists across restarts.
    /// </summary>
    public Task SaveSettingsAsync() => SaveCoreAsync();

    private async Task SaveSettingsAsync(ServerProfile profile, IReadOnlyList<SavedAccount> accounts)
    {
        int index = Servers.IndexOf(SelectedServer!);
        var profiles = Servers.ToArray();
        profiles[index] = profile;
        await _settings.SaveAsync(new(profiles, profile.Id, accounts, _savedGroups.ToArray()));
        _updatingProfile = true;
        try
        {
            Servers[index] = profile;
            SelectedServer = profile;
        }
        finally
        {
            _updatingProfile = false;
        }
    }

    [RelayCommand]
    private Task AccountAsync() =>
        RunAsync(async cancellation =>
        {
            if (!IsConnected)
            {
                await ConnectCoreAsync(cancellation);
            }
            if (!WorldReady)
            {
                return;
            }
            using var api = _apiFactory(ApiAddress, CertificateAuthorityPath.Trim());
            if (CreateAccount)
            {
                if (Password != ConfirmPassword)
                {
                    throw new InvalidDataException("The passwords do not match.");
                }
                await api.RegisterAsync(new(UserName, Password, DeveloperAccount, DeveloperCode), cancellation);
            }
            var session = await api.SignInAsync(new(UserName, Password, RememberMe), cancellation);
            ForgetPendingRefresh(ApiAddress, session.UserName);
            SaveSession(ApiAddress, session);
            await AcceptSessionAsync(session);
            Status = "Signed in. Select a prepared client and press Play.";
        });

    private async Task AcceptSessionAsync(SessionReply session)
    {
        _session = session;
        _sessionAddress = ApiAddress;
        UserName = session.UserName;
        RememberMe = session.RefreshToken is not null;
        IsSignedIn = true;
        AccountStatus = session.Developer ? session.UserName + " · Developer" : session.UserName;
        Password = "";
        ConfirmPassword = "";
        DeveloperCode = "";
        var savedIndex = _savedAccounts.FindIndex(saved =>
            saved.ServerProfileId == SelectedServer!.Id && saved.AccountId == session.AccountId
        );
        var saved = savedIndex >= 0 ? _savedAccounts[savedIndex] : null;
        var account =
            saved is not null && saved.UserName == session.UserName && saved.Developer == session.Developer
                ? saved
                : new SavedAccount(SelectedServer!.Id, session.AccountId, session.UserName, session.Developer)
                {
                    DefaultPilotId = saved?.DefaultPilotId,
                    IsRunning = saved?.IsRunning ?? false,
                };
        if (!ReferenceEquals(account, saved) && saved is { HasLoadedRoster: true })
        {
            account.Pilots = saved.Pilots;
        }
        _selectingAccount = true;
        try
        {
            if (saved is null)
            {
                _savedAccounts.Add(account);
                var insertIndex = Accounts.Count;
                for (var i = 0; i < Accounts.Count; i++)
                {
                    if (string.Compare(account.UserName, Accounts[i].UserName, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        insertIndex = i;
                        break;
                    }
                }
                Accounts.Insert(insertIndex, account);
            }
            else if (!ReferenceEquals(saved, account))
            {
                _savedAccounts[savedIndex] = account;
                Accounts[Accounts.IndexOf(saved)] = account;
            }
            SelectedAccount = account;
        }
        finally
        {
            _selectingAccount = false;
        }
        _accountBeforeAdd = null;
        ShowAccountDialog = false;
        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(ShowFirstAccountHint));
        StartPilotLoad(account, session.AccessToken);
        await SaveCoreAsync();
    }

    [RelayCommand]
    private Task SignOutAsync() =>
        RunAsync(async cancellation =>
        {
            if (SelectedAccount is not { } account || SelectedServer is not { } profile || account.ServerProfileId != profile.Id)
            {
                return;
            }
            var session = _session?.AccountId == account.AccountId ? _session : null;
            string address = session is null ? profile.ApiAddress : _sessionAddress!;
            string key = address + "\n" + account.AccountId;
            session ??= _sessions.GetValueOrDefault(key);
            var remaining = _savedAccounts
                .Where(saved => saved.ServerProfileId != profile.Id || saved.AccountId != account.AccountId)
                .ToArray();
            if (string.Equals(profile.UserName, account.UserName, StringComparison.OrdinalIgnoreCase))
            {
                profile = profile with { UserName = "" };
            }

            ForgetPendingRefresh(address, account.UserName);
            _credentials.Write(address, account.UserName, null);
            await SaveSettingsAsync(profile, remaining);

            _savedAccounts.Clear();
            _savedAccounts.AddRange(remaining);
            _sessions.Remove(key);
            CancelPilotLoad();
            _session = null;
            _sessionAddress = null;
            IsSignedIn = false;
            SelectedAccount = null;
            UserName = profile.UserName;
            Password = "";
            ConfirmPassword = "";
            DeveloperCode = "";
            AccountStatus = "Sign in to your Eden account";
            Accounts.Remove(account);
            OnPropertyChanged(nameof(HasAccounts));
            OnPropertyChanged(nameof(ShowFirstAccountHint));
            Status = "Account removed from this launcher.";
            if (session is null)
            {
                return;
            }
            try
            {
                using var api = _apiFactory(address, profile.CertificateAuthorityPath);
                await api.SignOutAsync(session.AccessToken, cancellation);
            }
            catch (Exception error) when (error is OperationCanceledException || IsOperationError(error))
            {
                IsError = true;
                Status = "Account removed from this launcher. Server sign-out could not be confirmed.";
            }
        });

    [RelayCommand]
    private Task UseClientAsync() => RunAsync(ValidateClientCoreAsync);

    private async Task ValidateClientCoreAsync(CancellationToken cancellation)
    {
        ClientReady = false;
        ClientStatus = "Client verification required.";
        await _installation.AdoptAsync(ClientRoot, cancellation);
        ClientReady = true;
        ClientStatus = "READY · Client build 3662168 verified";
        Status = "Client verified and ready to launch.";
        await SaveCoreAsync();
    }

    [RelayCommand]
    private Task PrepareAsync() =>
        RunAsync(async cancellation =>
        {
            ClientReady = false;
            var progress = new Progress<PreparationProgress>(value =>
            {
                PreparationPercent = value.Percent;
                ClientStatus = $"{value.Percent:F0}% · {value.FileName}";
            });
            await Task.Run(() => _installation.PrepareAsync(SourceRoot, ClientRoot, progress, cancellation), cancellation);
            ClientReady = true;
            PreparationPercent = 100;
            ClientStatus = "READY · Client preparation complete";
            Status = "Your isolated Eden client is ready.";
            await SaveCoreAsync();
        });

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task PlayAsync() => LaunchGameAsync(pilotId: null, useAccountPilot: true);

    private async Task LaunchGameAsync(long? pilotId, bool useAccountPilot = false)
    {
        await RunAsync(async cancellation =>
        {
            string address = ApiAddress;
            string authority = CertificateAuthorityPath.Trim();
            string root = ClientRoot;
            var logLite = SelectedLogLiteOptions;
            var session = _session ?? throw new InvalidOperationException("Sign in before launching the game.");
            var account = SelectedAccount ?? throw new InvalidOperationException("Choose an account before launching the game.");
            using var api = _apiFactory(address, authority);
            var server = await api.ServerAsync(cancellation);
            SetConnected(server);
            if (!WorldReady)
            {
                return;
            }
            var request = await _build.CreateLaunchRequestAsync(root, server, cancellation);
            if (useAccountPilot)
            {
                if (account.PreferredPilotId is null)
                {
                    await _pilotLoad.WaitAsync(cancellation);
                }
                pilotId = account.PreferredPilotId;
            }
            var result = await RequestLaunchAsync(api, address, account, session, request, cancellation);
            if (result is null)
            {
                if (ApiAddress == address && SelectedAccount == account)
                {
                    ShowSignIn(account.UserName);
                    Status = "Your sign-in expired. Sign in again.";
                }
                return;
            }
            var (current, launch) = result.Value;
            if (server.ClientPackage is not null)
            {
                Status = "Checking server skill updates…";
            }
            launch = await ClientSkillArchive.DownloadForLaunchAsync(api, root, server, current, launch, cancellation);
            await _launcher.LaunchAsync(root, server, current, launch, authority, cancellation, logLite, pilotId);
            RunningCount = _launcher.RunningCount;
            Status = "Game launched. Fly safe.";
        });
    }

    /// <summary>
    /// Launches the selected account without preselecting a pilot
    /// (no /autoSelectCharacter argument is sent to the client).
    /// </summary>
    public Task LaunchWithoutPreselectionAsync() => LaunchGameAsync(null);

    /// <summary>
    /// Launches the selected account with the specified pilot preselected.
    /// </summary>
    public Task LaunchWithPilotAsync(long pilotId) => LaunchGameAsync(pilotId);

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy)
        {
            return;
        }
        IsBusy = true;
        IsError = false;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        try
        {
            await operation(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Status = cancellation.IsCancellationRequested
                ? "Operation cancelled. You can resume preparation later."
                : "The server timed out.";
        }
        catch (LauncherApiException error) when (error.Code is "world_setup_required" or "world_starting")
        {
            WaitForWorld(error.Code == "world_setup_required" ? WorldStatus.SetupRequired : WorldStatus.Starting, null);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            IsError = true;
            Status = OperationErrorMessage(error);
        }
        finally
        {
            _operation = null;
            IsBusy = false;
        }
    }

    private static string OperationErrorMessage(Exception error) =>
        error switch
        {
            HttpRequestException => "Could not reach the server. Check its address and certificate.",
            FormatException or System.Text.Json.JsonException => "The server returned invalid data. Check its address and try again.",
            _ => error.Message,
        };

    private static bool IsOperationError(Exception error) =>
        error
            is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or ArgumentException
                or FormatException
                or System.Text.Json.JsonException
                or System.Security.Cryptography.CryptographicException
                or HttpRequestException
                or LauncherApiException;
}
