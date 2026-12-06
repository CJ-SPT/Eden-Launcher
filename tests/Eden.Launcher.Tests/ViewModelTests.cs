using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eden.Launcher.Core;

[assembly: AvaloniaTestApplication(typeof(Eden.Launcher.Tests.TestApplication))]

namespace Eden.Launcher.Tests;

public static class TestApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class ViewModelTests
{
    [AvaloniaFact]
    public async Task PrivateCaCertificatePersistsForOnlyItsServerAndCanBeCleared()
    {
        string directory = Directory.CreateTempSubdirectory("eden-launcher-ca-").FullName;
        try
        {
            var remote = new ServerProfile { ApiAddress = "https://remote.example" };
            var local = new ServerProfile();
            var store = new SettingsStore(directory);
            await store.SaveAsync(new([remote, local], remote.Id));

            string path = Path.Combine(directory, "remote-ca.cer");
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Eden Test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            await File.WriteAllBytesAsync(path, root.Export(X509ContentType.Cert), TestContext.Current.CancellationToken);

            var api = new Api();
            string? connectedAuthority = null;
            ILauncherApiClient Connect(string address, string? authority)
            {
                connectedAuthority = authority;
                return api;
            }
            var model = new MainViewModel(store, new Credentials(), new Installation(), new Launcher(), Connect);
            await model.InitializeAsync();
            Assert.True(model.IsConnected);
            model.CertificateAuthorityPath = path + ".missing";
            Assert.False(model.IsConnected);
            await model.SaveServerCommand.ExecuteAsync(null);
            Assert.Contains("Could not read the server CA certificate", model.Status);
            Assert.Null((await store.LoadAsync()).Servers[0].CertificateAuthorityPath);
            model.CertificateAuthorityPath = path;
            await model.SaveServerCommand.ExecuteAsync(null);
            Assert.False(model.IsError);

            var reopened = new MainViewModel(store, new Credentials(), new Installation(), new Launcher(), Connect);
            await reopened.InitializeAsync();
            Assert.True(reopened.IsConnected);
            Assert.Equal(path, reopened.CertificateAuthorityPath);
            Assert.Equal(path, connectedAuthority);
            reopened.SelectedServer = reopened.Servers.Single(profile => profile.Id == local.Id);
            Assert.Empty(reopened.CertificateAuthorityPath);
            await reopened.ConnectCommand.ExecuteAsync(null);
            Assert.Equal("", connectedAuthority);
            reopened.SelectedServer = reopened.Servers.Single(profile => profile.Id == remote.Id);
            Assert.Equal(path, reopened.CertificateAuthorityPath);
            reopened.CertificateAuthorityPath = "";
            await reopened.SaveServerCommand.ExecuteAsync(null);
            Assert.All((await store.LoadAsync()).Servers, profile => Assert.Null(profile.CertificateAuthorityPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task WorldSetupBlocksAccountsUntilTheServerIsReady()
    {
        const string administrationUrl = "http://127.0.0.1:26003";
        const string setupUrl = administrationUrl + "/world/setup";
        var api = new Api
        {
            PendingServer = Task.FromResult(
                Api.Server with
                {
                    WorldStatus = WorldStatus.SetupRequired,
                    WorldSetupUrl = setupUrl,
                    AdministrationUrl = administrationUrl,
                }
            ),
        };
        var credentials = new Credentials();
        var model = Create(api, credentials);
        await model.InitializeAsync();
        Assert.True(model.IsConnected);
        Assert.True(model.WorldUnavailable);
        Assert.Equal(new Uri(setupUrl), model.WorldSetupUri);
        Assert.False(model.OpenAccountCommand.CanExecute(null));
        Assert.False(model.CanEditAccount);

        model.UserName = "Test Pilot";
        model.Password = model.ConfirmPassword = "secret";
        model.CreateAccount = true;
        await model.AccountCommand.ExecuteAsync(null);
        Assert.Null(api.Registration);
        Assert.False(model.IsSignedIn);
        Assert.Equal(0, api.SignInCalls);
        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            Assert.Contains(
                window.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Open world setup") && button.IsVisible
            );
            var admin = window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Server admin"));
            Assert.False(admin.IsVisible);
            api.PendingServer = Task.FromResult(Api.Server with { WorldStatus = WorldStatus.Starting });
            await model.ConnectCommand.ExecuteAsync(null);
            Assert.Equal("Starting world", model.WorldHeading);
            Assert.Null(model.WorldSetupUri);
            Assert.False(model.OpenAccountCommand.CanExecute(null));

            api.PendingServer = Task.FromResult(Api.Server with { AdministrationUrl = administrationUrl });
            await model.ConnectCommand.ExecuteAsync(null);
            Assert.True(model.WorldReady);
            Assert.Equal(new Uri(administrationUrl), model.AdministrationUri);
            Assert.True(admin.IsVisible);
            Assert.True(model.OpenAccountCommand.CanExecute(null));
            model.OpenAccountCommand.Execute(null);
            Assert.True(model.ShowAccountDialog);
            model.UserName = "Test Pilot";
            model.Password = model.ConfirmPassword = "secret";
            model.CreateAccount = true;
            await model.AccountCommand.ExecuteAsync(null);
            Assert.NotNull(api.Registration);
            Assert.True(model.IsSignedIn);
            Assert.Equal(1, api.SignInCalls);

            api.PendingServer = Task.FromResult(Api.Server with { WorldStatus = WorldStatus.SetupRequired });
            await model.ConnectCommand.ExecuteAsync(null);
            Assert.False(model.IsSignedIn);
            Assert.False(model.ShowAccountDialog);
            Assert.Single(model.Accounts);
            Assert.Equal(0, api.RefreshCalls);
            Assert.Equal("Ask the server administrator to complete world setup.", model.WorldInstructions);
            Assert.Null(model.AdministrationUri);
            Assert.False(admin.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PlayRequiresSignInAndVerifiedClientAndSecretsAreCleared()
    {
        var api = new Api();
        var credentials = new Credentials();
        var model = Create(api, credentials);
        await model.InitializeAsync();
        Assert.False(model.CanPlay);
        model.UserName = "Developer";
        model.Password = "secret";
        model.ConfirmPassword = model.Password;
        model.CreateAccount = true;
        model.DeveloperAccount = true;
        model.DeveloperCode = "test invitation";
        model.RememberMe = true;
        await model.AccountCommand.ExecuteAsync(null);
        Assert.True(model.IsSignedIn);
        Assert.True(api.Registration!.Developer);
        Assert.Equal("secret", api.Registration.Password);
        Assert.Equal("test invitation", api.Registration.DeveloperCode);
        Assert.Empty(model.Password);
        Assert.Empty(model.DeveloperCode);
        Assert.Equal("refresh", credentials.Value);
        model.ClientRoot = "fixture";
        await model.UseClientCommand.ExecuteAsync(null);
        Assert.True(model.CanPlay);
        var window = new MainWindow { DataContext = model };
        window.Show();
        Assert.Contains(
            window.GetVisualDescendants().OfType<Button>(),
            button => button.Command == model.PrimaryActionCommand && button.IsEnabled
        );
        var accounts = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("accounts"));
        Assert.Single(accounts.Items);
        await model.SignOutCommand.ExecuteAsync(null);
        Assert.False(model.CanPlay);
        Assert.Empty(accounts.Items);
        Assert.False(model.HasAccounts);
        Assert.Null(model.SelectedAccount);
        Assert.Null(credentials.Value);
        Assert.True(api.SignedOut);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PilotsRenderOnTheAccountCard()
    {
        var location = new PilotLocation("Region", "Constellation", "System", "Station");
        var api = new Api { PilotsResult = [new PilotReply(1, "Ace", "Alpha", location), new PilotReply(2, "Nova", "Alpha", location)] };
        var credentials = new Credentials();
        var model = Create(api, credentials);
        await model.InitializeAsync();
        model.UserName = "Developer";
        model.Password = "secret";
        model.ConfirmPassword = model.Password;
        model.RememberMe = true;
        await model.AccountCommand.ExecuteAsync(null);
        Assert.True(model.IsSignedIn);
        Assert.Equal(1, api.PilotsCalls);
        Assert.Equal("access", api.PilotsAccessToken);
        Assert.Equal(2, model.Accounts.Single().Pilots.Count);

        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            var accounts = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("accounts"));
            Assert.Single(accounts.Items);
            var itemsControl = window
                .GetVisualDescendants()
                .OfType<ItemsControl>()
                .Single(ic => ic.ItemsSource == model.Accounts.Single().Pilots);
            Assert.Equal(2, itemsControl.Items.Count);
            var rows = itemsControl.GetVisualDescendants().OfType<Border>().Where(border => border.Classes.Contains("pilot-row")).ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Contains("chosen", rows[0].Classes);
            Assert.DoesNotContain("chosen", rows[1].Classes);

            var position = rows[1].TranslatePoint(new Point(20, 20), window)!.Value;
            window.MouseDown(position, MouseButton.Left);
            window.MouseUp(position, MouseButton.Left);
            Assert.Equal(2L, model.SelectedAccount!.DefaultPilotId);
            Assert.DoesNotContain("chosen", rows[0].Classes);
            Assert.Contains("chosen", rows[1].Classes);
            Assert.True(rows[1].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Station").IsEffectivelyVisible);
            Assert.False(rows[0].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Station").IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AccountCardPortraitsUseTheActiveClientCacheAndFallBackWhenMissing()
    {
        var root = Directory.CreateTempSubdirectory("eden-portrait-test-");
        var api = new Api { PilotsResult = [new PilotReply(1, "Ace", "Omega", null), new PilotReply(2, "Nova", "Omega", null)] };
        var model = Create(api, new Credentials());
        await model.InitializeAsync();
        model.UserName = "Developer";
        await model.AccountCommand.ExecuteAsync(null);
        var rendered = root.CreateSubdirectory("Storage").CreateSubdirectory("scene_portraits");
        var submitted = root.CreateSubdirectory("Pictures").CreateSubdirectory("Characters");
        foreach (string path in new[] { Path.Combine(rendered.FullName, "1_128x128.jpg"), Path.Combine(submitted.FullName, "2_256.jpg") })
        {
            using var fixture = AssetLoader.Open(new Uri("avares://Eden.Desktop/Assets/eve-feature.jpg"));
            using var target = File.Create(path);
            fixture.CopyTo(target);
        }
        model.PortraitCacheDirectory = root.FullName;
        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            var portraits = window.GetVisualDescendants().OfType<PilotPortrait>().ToArray();
            Assert.Equal(2, portraits.Length);
            Assert.All(portraits, portrait => Assert.NotNull(portrait.Source));
            Assert.Equal("Omega", model.SelectedAccount!.CloneGrade);
            model.PortraitCacheDirectory = Path.Combine(root.FullName, "another-cache");
            Assert.All(portraits, portrait => Assert.Null(portrait.Source));
            model.PortraitCacheDirectory = root.FullName;
            Assert.All(portraits, portrait => Assert.NotNull(portrait.Source));
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AccountCardDoubleClickHonorsPilotPreselection(bool clickPilot)
    {
        var root = Directory.CreateTempSubdirectory("eden-portrait-launch-test-");
        var manifest = root.CreateSubdirectory("tq");
        byte[] prefix = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(Path.Combine(manifest.FullName, "manifest.dat"), prefix, TestContext.Current.CancellationToken);
        var build = new ClientBuild([], prefix.Length, Convert.ToHexString(SHA256.HashData(prefix)));
        var api = new Api { PilotsResult = [new PilotReply(44, "Ace", "Alpha", null)] };
        var launcher = new Launcher();
        var model = new MainViewModel(new Settings(), new Credentials(), new Installation(), launcher, (_, _) => api, build);
        await model.InitializeAsync();
        model.UserName = "Developer";
        await model.AccountCommand.ExecuteAsync(null);
        model.ClientRoot = root.FullName;
        await model.UseClientCommand.ExecuteAsync(null);
        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            var target = window
                .GetVisualDescendants()
                .OfType<Border>()
                .Single(border => border.Classes.Contains(clickPilot ? "pilot-row" : "account-footer"));
            var position = target.TranslatePoint(new Point(20, 10), window)!.Value;
            for (int click = 0; click < 2; click++)
            {
                window.MouseDown(position, MouseButton.Left);
                window.MouseUp(position, MouseButton.Left);
            }
            var launch = await launcher.FirstPilotLaunch.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.Equal((model.SelectedAccount!.AccountId, clickPilot ? (long?)44 : null), launch);
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingAccountsDoesNotWaitForPilotRosters()
    {
        var pilot = new PilotReply(1, "Ace", "Alpha", null);
        var api = new Api { PilotsResult = [pilot] };
        var model = Create(api, new Credentials());
        await model.InitializeAsync();
        model.UserName = "First";
        await model.AccountCommand.ExecuteAsync(null);
        var first = model.Accounts.Single();
        first.DefaultPilotId = pilot.PilotId;
        model.OpenAccountCommand.Execute(null);
        model.UserName = "Second";
        api.SignInAccountId++;
        await model.AccountCommand.ExecuteAsync(null);
        var second = model.SelectedAccount;

        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            var accounts = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("accounts"));
            var delayedRoster = new TaskCompletionSource<IReadOnlyList<PilotReply>>();
            api.PendingPilots = delayedRoster.Task;
            accounts.SelectedItem = first;
            Assert.False(model.IsBusy);
            Assert.True(accounts.IsEnabled);
            Assert.True(model.IsSignedIn);
            Assert.Same(first, model.SelectedAccount);
            Assert.Same(first, model.Accounts[0]);
            Assert.Equal(pilot.PilotId, first.DefaultPilotId);
            Assert.Equal(pilot, Assert.Single(first.Pilots));
            Assert.Equal(3, api.PilotsCalls);

            var updatedPilot = new PilotReply(2, "Nova", "Omega", null);
            api.PendingPilots = null;
            api.PilotsResult = [updatedPilot];
            accounts.SelectedItem = second;
            Assert.False(model.IsBusy);
            Assert.Same(second, model.SelectedAccount);
            Assert.Equal("Second", model.UserName);
            Assert.Equal(updatedPilot, Assert.Single(second!.Pilots));

            delayedRoster.SetResult([]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Equal(pilot, Assert.Single(first.Pilots));
            Assert.Equal(updatedPilot, Assert.Single(second.Pilots));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SlowRememberedSignInDoesNotBlockSwitchingToAnotherAccount()
    {
        var api = new Api { SessionExpiry = 0 };
        var model = Create(api, new Credentials());
        await model.InitializeAsync();
        model.UserName = "Developer";
        await model.AccountCommand.ExecuteAsync(null);
        var developer = model.Accounts.Single();
        model.OpenAccountCommand.Execute(null);
        model.UserName = "Other";
        api.SignInAccountId++;
        api.SessionExpiry = long.MaxValue;
        await model.AccountCommand.ExecuteAsync(null);
        var other = model.SelectedAccount;

        var refresh = new TaskCompletionSource<SessionReply>();
        api.PendingRefresh = refresh.Task;
        var window = new MainWindow { DataContext = model };
        window.Show();
        try
        {
            var accounts = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("accounts"));
            accounts.SelectedItem = developer;
            Assert.Equal("Developer", model.SelectedAccountName);
            Assert.True(accounts.IsEnabled);
            Assert.False(model.IsSignedIn);

            accounts.SelectedItem = other;
            Assert.Same(other, model.SelectedAccount);
            Assert.True(model.IsSignedIn);
            Assert.Equal("Other", model.UserName);
            Assert.False(refresh.Task.IsCompleted);

            accounts.SelectedItem = developer;
            Assert.True(accounts.IsEnabled);
            accounts.SelectedItem = other;
            Assert.True(model.IsSignedIn);
            Assert.Equal(1, api.RefreshCalls);

            refresh.SetResult(new(developer.AccountId, developer.UserName, "renewed-access", long.MaxValue, "rotated-refresh", true));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Same(other, model.SelectedAccount);
            Assert.Equal("Other", model.UserName);

            accounts.SelectedItem = developer;
            Assert.True(model.IsSignedIn);
            Assert.Equal("renewed-access", api.PilotsAccessToken);
            Assert.Equal(1, api.RefreshCalls);
        }
        finally
        {
            refresh.TrySetCanceled();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PlayUsesDefaultPilotIdWhenSet()
    {
        string root = Directory.CreateTempSubdirectory("eden-launch-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tq"));
            byte[] prefix = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(Path.Combine(root, "tq", "manifest.dat"), prefix, TestContext.Current.CancellationToken);
            var api = new Api { PilotsResult = [new PilotReply(1, "Ace", "Alpha", null), new PilotReply(2, "Nova", "Alpha", null)] };
            var credentials = new Credentials();
            var launcher = new Launcher();
            var build = new ClientBuild([], prefix.Length, Convert.ToHexString(SHA256.HashData(prefix)));
            var model = new MainViewModel(new Settings(), credentials, new Installation(), launcher, (_, _) => api, build);
            await model.InitializeAsync();
            model.UserName = "Developer";
            model.Password = "secret";
            model.RememberMe = true;
            await model.AccountCommand.ExecuteAsync(null);
            Assert.True(model.IsSignedIn);

            var account = model.SelectedAccount!;
            Assert.Null(account.DefaultPilotId);
            Assert.Equal(2, account.Pilots.Count);

            // Select the second pilot
            account.DefaultPilotId = 2;
            Assert.Equal(2L, account.DefaultPilotId);

            model.ClientRoot = root;
            await model.UseClientCommand.ExecuteAsync(null);
            await model.PlayCommand.ExecuteAsync(null);

            Assert.Single(launcher.LaunchedAccountPilotIds);
            Assert.Equal(2L, launcher.LaunchedAccountPilotIds[0].PilotId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task PlayFallsBackToFirstPilotWhenDefaultPilotIdIsNotSet()
    {
        string root = Directory.CreateTempSubdirectory("eden-launch-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tq"));
            byte[] prefix = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(Path.Combine(root, "tq", "manifest.dat"), prefix, TestContext.Current.CancellationToken);
            var delayedRoster = new TaskCompletionSource<IReadOnlyList<PilotReply>>();
            var api = new Api { PendingPilots = delayedRoster.Task };
            var credentials = new Credentials();
            var launcher = new Launcher();
            var build = new ClientBuild([], prefix.Length, Convert.ToHexString(SHA256.HashData(prefix)));
            var model = new MainViewModel(new Settings(), credentials, new Installation(), launcher, (_, _) => api, build);
            await model.InitializeAsync();
            model.UserName = "Developer";
            model.Password = "secret";
            model.RememberMe = true;
            await model.AccountCommand.ExecuteAsync(null);
            Assert.True(model.IsSignedIn);

            var account = model.SelectedAccount!;
            Assert.Null(account.DefaultPilotId);

            model.ClientRoot = root;
            await model.UseClientCommand.ExecuteAsync(null);
            var play = model.PlayCommand.ExecuteAsync(null);
            Assert.False(play.IsCompleted);
            delayedRoster.SetResult([new PilotReply(1, "Ace", "Alpha", null), new PilotReply(2, "Nova", "Alpha", null)]);
            await play;

            Assert.Single(launcher.LaunchedAccountPilotIds);
            Assert.Equal(1L, launcher.LaunchedAccountPilotIds[0].PilotId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task DefaultPilotIdIsPersistedInSettings()
    {
        string directory = Directory.CreateTempSubdirectory("eden-launcher-pilot-").FullName;
        try
        {
            var settings = new SettingsStore(directory);
            var api = new Api { PilotsResult = [new PilotReply(1, "Ace", "Alpha", null), new PilotReply(2, "Nova", "Alpha", null)] };
            var credentials = new Credentials();
            var model = new MainViewModel(settings, credentials, new Installation(), new Launcher(), (_, _) => api);
            await model.InitializeAsync();
            model.UserName = "Developer";
            model.Password = "secret";
            model.ConfirmPassword = model.Password;
            model.RememberMe = true;
            await model.AccountCommand.ExecuteAsync(null);
            Assert.True(model.IsSignedIn);

            var account = model.SelectedAccount!;
            account.DefaultPilotId = 2;
            await model.SaveServerCommand.ExecuteAsync(null);

            var saved = await settings.LoadAsync();
            Assert.NotNull(saved.Accounts);
            var savedAccount = Assert.Single(saved.Accounts);
            Assert.Equal(2L, savedAccount.DefaultPilotId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignOutRemovesOnlyTheCurrentAccountFromSavedSettings(bool serverUnavailable)
    {
        string directory = Directory.CreateTempSubdirectory("eden-launcher-sign-out-").FullName;
        try
        {
            var profile = new ServerProfile();
            var otherProfile = new ServerProfile { ApiAddress = "https://other.example" };
            var otherAccount = new SavedAccount(profile.Id, 1000004, "Other pilot", false);
            var otherServerAccount = new SavedAccount(otherProfile.Id, 1000003, "Developer", true);
            var settings = new SettingsStore(directory);
            await settings.SaveAsync(new([profile, otherProfile], profile.Id, [otherAccount, otherServerAccount]));
            var credentials = new Credentials();
            var api = new Api { FailSignOut = serverUnavailable };
            var model = new MainViewModel(settings, credentials, new Installation(), new Launcher(), (_, _) => api);
            await model.InitializeAsync();
            model.UserName = "Developer";
            model.RememberMe = true;
            await model.AccountCommand.ExecuteAsync(null);
            Assert.True(model.IsSignedIn);
            Assert.Equal(2, model.Accounts.Count);
            api.BeforeSignOut = async () =>
            {
                Assert.Equal(otherAccount, Assert.Single(model.Accounts));
                Assert.Null(credentials.Value);
                var saved = await settings.LoadAsync();
                Assert.Equal(new[] { otherAccount, otherServerAccount }, saved.Accounts);
                Assert.Empty(saved.Servers.Single(server => server.Id == profile.Id).UserName);
            };

            await model.SignOutCommand.ExecuteAsync(null);

            Assert.True(api.SignedOut);
            Assert.Equal(serverUnavailable, model.IsError);
            Assert.False(model.IsSignedIn);
            Assert.Equal(otherAccount, Assert.Single(model.Accounts));
            Assert.Null(model.SelectedAccount);
            Assert.Empty(model.UserName);
            Assert.Null(credentials.Value);
            var reopened = new MainViewModel(new SettingsStore(directory), credentials, new Installation(), new Launcher(), (_, _) => api);
            await reopened.InitializeAsync();
            Assert.False(reopened.IsSignedIn);
            Assert.Empty(reopened.UserName);
            Assert.Equal(otherAccount, Assert.Single(reopened.Accounts));
            reopened.SelectedServer = reopened.Servers.Single(server => server.Id == otherProfile.Id);
            Assert.Equal(otherServerAccount, Assert.Single(reopened.Accounts));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedAccountCanBeRemovedWithoutAnActiveSession(bool serverUnavailable)
    {
        string directory = Directory.CreateTempSubdirectory("eden-launcher-remove-account-").FullName;
        try
        {
            var profile = new ServerProfile { UserName = "Developer" };
            var account = new SavedAccount(profile.Id, 1000003, profile.UserName, true);
            var settings = new SettingsStore(directory);
            await settings.SaveAsync(new([profile], profile.Id, [account]));
            ICredentialStore credentials = serverUnavailable
                ? new Credentials { Value = "old refresh" }
                : new WindowsCredentialStore(Path.Combine(directory, "credentials"));
            var api = new Api { Offline = serverUnavailable };
            var model = new MainViewModel(settings, credentials, new Installation(), new Launcher(), (_, _) => api);
            await model.InitializeAsync();
            var window = new MainWindow { DataContext = model };
            window.Show();
            try
            {
                var accounts = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Classes.Contains("accounts"));
                model.SelectedAccount = model.Accounts.Single();
                // Wait for the async account-selection flow to complete before asserting UI state.
                using var selectionCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (model.IsBusy)
                {
                    await Task.Delay(50, selectionCts.Token);
                }
                Assert.False(model.IsSignedIn);
                Assert.Equal(!serverUnavailable, model.ShowAccountDialog);
                if (model.ShowAccountDialog)
                {
                    model.CloseAccountCommand.Execute(null);
                    Assert.False(model.ShowAccountDialog);
                }
                var remove = window.GetVisualDescendants().OfType<Button>().Single(button => button.Command == model.SignOutCommand);
                Assert.True(remove.IsVisible);
                Assert.True(remove.IsEnabled);
                Assert.Equal("Remove account", remove.Content);

                await model.SignOutCommand.ExecuteAsync(null);

                Assert.Empty(accounts.Items);
                Assert.False(remove.IsVisible);
                Assert.False(model.IsError);
                Assert.False(api.SignedOut);
                Assert.Null(credentials.Read(profile.ApiAddress, account.UserName));
            }
            finally
            {
                window.Close();
            }
            api.Offline = false;
            var reopened = new MainViewModel(settings, credentials, new Installation(), new Launcher(), (_, _) => api);
            await reopened.InitializeAsync();
            Assert.Empty(reopened.Accounts);
            Assert.Empty(reopened.UserName);
            Assert.False(reopened.IsSignedIn);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task RememberedSessionRestoresWithoutPersistingAPassword()
    {
        var credentials = new Credentials { Value = "old refresh" };
        var model = Create(new Api(), credentials, "Pilot");
        await model.InitializeAsync();
        Assert.True(model.IsSignedIn);
        Assert.True(model.RememberMe);
        Assert.Empty(model.Password);
        Assert.Equal("refresh", credentials.Value);
    }

    [AvaloniaFact]
    public async Task EmptyUserNameDoesNotQueryRememberedCredentials()
    {
        var credentials = new Credentials { Value = "refresh" };
        var model = Create(new Api(), credentials);

        await model.InitializeAsync();

        Assert.False(model.IsSignedIn);
        Assert.Equal(0, credentials.ReadCalls);
    }

    [AvaloniaFact]
    public async Task OfflineServerAndPasswordMismatchLeavePlayDisabled()
    {
        var api = new Api { Offline = true };
        var model = Create(api, new Credentials());
        await model.InitializeAsync();
        Assert.False(model.IsConnected);
        Assert.False(model.CanPlay);
        Assert.True(model.IsError);
        api.Offline = false;
        await model.ConnectCommand.ExecuteAsync(null);
        model.CreateAccount = true;
        model.Password = "a long test password";
        model.ConfirmPassword = "different";
        await model.AccountCommand.ExecuteAsync(null);
        Assert.Null(api.Registration);
        Assert.False(model.IsSignedIn);
        Assert.Contains("do not match", model.Status);
    }

    [AvaloniaFact]
    public async Task ConnectRestoresRememberedSignInAfterStartingDuringAnOutage()
    {
        var api = new Api { Offline = true };
        var credentials = new Credentials { Value = "old refresh" };
        var model = Create(api, credentials, "Pilot");
        await model.InitializeAsync();
        model.ClientRoot = "prepared-client";
        Assert.False(model.IsSignedIn);
        Assert.Equal("old refresh", credentials.Value);
        Assert.Equal(0, api.RefreshCalls);

        api.Offline = false;
        await model.ConnectCommand.ExecuteAsync(null);

        Assert.True(model.CanPlay);
        Assert.False(model.ShowAccountDialog);
        Assert.Equal("refresh", credentials.Value);
        Assert.Equal(1, api.RefreshCalls);
        await model.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(1, api.RefreshCalls);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlayRenewsRejectedAccessOrOpensSignInIfRefreshExpired(bool rejectRefresh)
    {
        string root = Directory.CreateTempSubdirectory("eden-launch-reauth-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tq"));
            byte[] prefix = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(Path.Combine(root, "tq", "manifest.dat"), prefix, TestContext.Current.CancellationToken);
            var api = new Api();
            var credentials = new Credentials();
            var launcher = new Launcher();
            var build = new ClientBuild([], prefix.Length, Convert.ToHexString(SHA256.HashData(prefix)));
            var model = new MainViewModel(new Settings(), credentials, new Installation(), launcher, (_, _) => api, build);
            await model.InitializeAsync();
            model.UserName = "Developer";
            model.Password = "test password";
            await model.AccountCommand.ExecuteAsync(null);
            Assert.True(model.RememberMe);
            Assert.Equal("refresh", credentials.Value);
            model.ClientRoot = root;
            await model.UseClientCommand.ExecuteAsync(null);
            model.RunLogLite = true;
            model.LogLitePath = " LogLite.exe ";
            api.RejectNextAccess = true;
            api.RejectRefresh = rejectRefresh;

            await model.PlayCommand.ExecuteAsync(null);

            Assert.Equal(1, api.RefreshCalls);
            Assert.Equal(!rejectRefresh, model.IsSignedIn);
            Assert.Equal(rejectRefresh, model.ShowAccountDialog);
            Assert.Equal("Developer", model.UserName);
            if (rejectRefresh)
            {
                Assert.Equal(new[] { "access" }, api.LaunchAttempts);
                Assert.Null(launcher.LaunchedSession);
                Assert.Null(credentials.Value);
            }
            else
            {
                Assert.Equal(new[] { "access", "access-renewed" }, api.LaunchAttempts);
                Assert.Equal("access-renewed", launcher.LaunchedSession!.AccessToken);
                Assert.Equal(new LogLiteOptions("LogLite.exe"), launcher.LogLite);
                Assert.Equal("refresh", credentials.Value);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task EditingServerAddressDropsThePreviousAccountSession()
    {
        var model = Create(new Api(), new Credentials { Value = "refresh" }, "Pilot");
        await model.InitializeAsync();
        Assert.True(model.IsSignedIn);
        model.ApiAddress = "https://another.example";
        Assert.False(model.IsSignedIn);
        Assert.False(model.IsConnected);
        Assert.False(model.CanPlay);
    }

    [AvaloniaFact]
    public async Task AccountsCannotInterruptPlayAndLaunchKeepsItsCapturedSession()
    {
        string root = Directory.CreateTempSubdirectory("eden-launch-race-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tq"));
            byte[] prefix = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(Path.Combine(root, "tq", "manifest.dat"), prefix, TestContext.Current.CancellationToken);
            var api = new Api();
            var launcher = new Launcher();
            var build = new ClientBuild([], prefix.Length, Convert.ToHexString(SHA256.HashData(prefix)));
            var model = new MainViewModel(new Settings(), new Credentials(), new Installation(), launcher, (_, _) => api, build);
            await model.InitializeAsync();
            model.UserName = "Developer";
            await model.AccountCommand.ExecuteAsync(null);
            model.ClientRoot = root;
            await model.UseClientCommand.ExecuteAsync(null);
            var pending = new TaskCompletionSource<ServerReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            api.PendingServer = pending.Task;
            var window = new MainWindow { DataContext = model };
            window.Show();
            Task play = model.PlayCommand.ExecuteAsync(null);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(model.IsBusy);
                Assert.False(model.OpenAccountCommand.CanExecute(null));
                Assert.False(window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Accounts")).IsEnabled);
                model.OpenAccountCommand.Execute(null);
                Assert.True(model.IsSignedIn);
                Assert.False(model.ShowAccountDialog);
                // A connection reset must not replace the identity already captured by the pending launch.
                model.ApiAddress = "https://another.example";
            }
            finally
            {
                pending.SetResult(Api.Server);
                await play;
                window.Close();
            }
            Assert.Equal("access", api.LaunchedAccess);
            Assert.Equal(1000003, launcher.LaunchedSession!.AccountId);
            Assert.Equal(root, launcher.LaunchedRoot);
            Assert.False(model.IsError);
            Assert.False(model.IsBusy);
            Assert.True(model.OpenAccountCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData("", "server address")]
    [InlineData("not a URL", "server address")]
    [InlineData("/relative/path", "HTTPS")]
    [InlineData("https://", "server address")]
    public async Task InvalidServerAddressesAreReportedByConnectAndSave(string address, string expectedMessage)
    {
        var model = new MainViewModel(new Settings(), new Credentials(), new Installation(), new Launcher());
        model.ApiAddress = address;
        await model.ConnectCommand.ExecuteAsync(null);
        Assert.True(model.IsError);
        Assert.False(model.IsConnected);
        Assert.False(model.CanPlay);
        Assert.False(model.IsBusy);
        Assert.Contains(expectedMessage, model.Status);
        await model.SaveServerCommand.ExecuteAsync(null);
        Assert.True(model.IsError);
        Assert.False(model.IsBusy);
        Assert.Contains(expectedMessage, model.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedServerRepliesAreReportedWithoutExposingTheirContents(bool json)
    {
        var api = new Api
        {
            ServerError = json ? new System.Text.Json.JsonException("private response") : new FormatException("private response"),
        };
        var model = Create(api, new Credentials());
        await model.InitializeAsync();
        Assert.True(model.IsError);
        Assert.False(model.IsBusy);
        Assert.False(model.IsConnected);
        Assert.Contains("invalid data", model.Status);
        Assert.DoesNotContain("private response", model.Status);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledClientRecheckClearsReadiness(bool cancelled)
    {
        var installation = new Installation();
        var api = new Api();
        var model = new MainViewModel(new Settings(), new Credentials(), installation, new Launcher(), (_, _) => api);
        await model.InitializeAsync();
        await model.AccountCommand.ExecuteAsync(null);
        model.ClientRoot = "fixture";
        await model.UseClientCommand.ExecuteAsync(null);
        Assert.True(model.CanPlay);
        installation.AdoptError = cancelled ? new OperationCanceledException() : new IOException("damaged client");
        await model.UseClientCommand.ExecuteAsync(null);
        Assert.False(model.ClientReady);
        Assert.False(model.CanPlay);
        Assert.False(model.PlayCommand.CanExecute(null));
        Assert.False(model.IsBusy);
        Assert.DoesNotContain("READY", model.ClientStatus);
        installation.AdoptError = null;
        await model.UseClientCommand.ExecuteAsync(null);
        Assert.True(model.CanPlay);
    }

    [AvaloniaFact]
    public async Task ExpiredSavedSignInClearsCredentialsAndOpensThePrefilledForm()
    {
        var api = new Api { SessionExpiry = 0 };
        var credentials = new Credentials();
        var model = Create(api, credentials);
        await model.InitializeAsync();
        model.UserName = "Developer";
        model.RememberMe = true;
        await model.AccountCommand.ExecuteAsync(null);
        var account = model.SelectedAccount!;
        model.SelectedAccount = null;
        api.RejectRefresh = true;
        model.SelectedAccount = account;
        Assert.False(model.IsBusy);
        Assert.False(model.IsSignedIn);
        Assert.False(model.CanPlay);
        Assert.Null(credentials.Value);
        Assert.True(model.ShowAccountDialog);
        Assert.Equal(account.UserName, model.UserName);
        Assert.Equal("Sign in to " + account.UserName, model.AccountStatus);
        Assert.Contains("expired", model.Status);
        Assert.Equal(1, api.RefreshCalls);
        model.SelectedAccount = null;
        model.SelectedAccount = account;
        Assert.Equal(1, api.RefreshCalls);
        api.SessionExpiry = long.MaxValue;
        await model.AccountCommand.ExecuteAsync(null);
        Assert.True(model.IsSignedIn);
        Assert.False(model.ShowAccountDialog);
        Assert.Equal("refresh", credentials.Value);
    }

    private static MainViewModel Create(Api api, Credentials credentials, string userName = "") =>
        new(new Settings(userName), credentials, new Installation(), new Launcher(), (_, _) => api);

    private sealed class Settings(string userName = "") : ISettingsStore
    {
        public Task<LauncherSettings> LoadAsync()
        {
            var settings = LauncherSettings.Default();
            return Task.FromResult(settings with { Servers = [settings.Servers[0] with { UserName = userName }] });
        }

        public Task SaveAsync(LauncherSettings settings) => Task.CompletedTask;

        public Task<string> SaveCertificateAuthorityAsync(byte[] certificate, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }

    private sealed class Credentials : ICredentialStore
    {
        public string? Value { get; set; }
        public int ReadCalls { get; private set; }

        public string? Read(string serverAddress, string userName)
        {
            ReadCalls++;
            return Value;
        }

        public void Write(string serverAddress, string userName, string? refreshToken) => Value = refreshToken;
    }

    private sealed class Installation : IClientInstallation
    {
        public Exception? AdoptError { get; set; }

        public Task AdoptAsync(string root, CancellationToken cancellation) =>
            AdoptError is { } error ? Task.FromException(error) : Task.CompletedTask;

        public Task PrepareAsync(
            string source,
            string destination,
            IProgress<PreparationProgress>? progress,
            CancellationToken cancellation
        ) => Task.CompletedTask;
    }

    private sealed class Launcher : IClientLauncher
    {
        public SessionReply? LaunchedSession { get; private set; }
        public string? LaunchedRoot { get; private set; }
        public LogLiteOptions? LogLite { get; private set; }
        public List<long?> LaunchedPilotIds { get; } = [];
        public List<(long AccountId, long? PilotId)> LaunchedAccountPilotIds { get; } = [];
        public TaskCompletionSource<(long AccountId, long? PilotId)> FirstPilotLaunch { get; } = new();
        public int RunningCount => 0;

        public bool IsRunning(string serverId, long accountId) => false;

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public Task LaunchAsync(
            string root,
            ServerReply server,
            SessionReply session,
            LaunchReply launch,
            string? certificateAuthorityPath,
            CancellationToken cancellation,
            LogLiteOptions? logLite = null,
            long? pilotId = null
        )
        {
            LaunchedSession = session;
            LaunchedRoot = root;
            LaunchedPilotIds.Add(pilotId);
            LaunchedAccountPilotIds.Add((session.AccountId, pilotId));
            LogLite = logLite;
            FirstPilotLaunch.TrySetResult((session.AccountId, pilotId));
            return Task.CompletedTask;
        }
    }

    private sealed class Api : ILauncherApiClient
    {
        public bool Offline { get; set; }
        public AccountRequest? Registration { get; private set; }
        public bool SignedOut { get; private set; }
        public bool FailSignOut { get; set; }
        public Func<Task>? BeforeSignOut { get; set; }
        public Task<ServerReply>? PendingServer { get; set; }
        public Exception? ServerError { get; set; }
        public bool RejectRefresh { get; set; }
        public Task<SessionReply>? PendingRefresh { get; set; }
        public bool RejectNextAccess { get; set; }
        public long SessionExpiry { get; set; } = long.MaxValue;
        public int RefreshCalls { get; private set; }
        public int SignInCalls { get; private set; }
        public long SignInAccountId { get; set; } = 1000003;
        public string? LaunchedAccess { get; private set; }
        public List<string> LaunchAttempts { get; } = [];
        public List<PilotReply> PilotsResult { get; set; } = [];
        public Task<IReadOnlyList<PilotReply>>? PendingPilots { get; set; }
        public int PilotsCalls { get; private set; }
        public string? PilotsAccessToken { get; private set; }
        public static ServerReply Server => new("test", "Test", 1, ClientBuild.Number, "localhost:26000", "http://localhost:26001");

        public Task<ServerReply> ServerAsync(CancellationToken cancellation = default) =>
            ServerError is { } error ? Task.FromException<ServerReply>(error)
            : Offline ? throw new HttpRequestException("offline")
            : PendingServer ?? Task.FromResult(Server);

        public Task<AccountReply> RegisterAsync(AccountRequest request, CancellationToken cancellation = default)
        {
            Registration = request;
            return Task.FromResult(new AccountReply(1000003, request.UserName, request.Developer));
        }

        public Task<SessionReply> SignInAsync(SignInRequest request, CancellationToken cancellation = default)
        {
            SignInCalls++;
            return Task.FromResult(
                new SessionReply(SignInAccountId, request.UserName, "access", SessionExpiry, request.RememberMe ? "refresh" : null, true)
            );
        }

        public Task<SessionReply> RefreshAsync(string refreshToken, CancellationToken cancellation = default)
        {
            RefreshCalls++;
            return RejectRefresh
                ? Task.FromException<SessionReply>(new LauncherApiException("unauthorized", "expired"))
                : PendingRefresh
                    ?? Task.FromResult(new SessionReply(1000003, "Developer", "access-renewed", SessionExpiry, "refresh", true));
        }

        public async Task SignOutAsync(string accessToken, CancellationToken cancellation = default)
        {
            SignedOut = true;
            if (BeforeSignOut is not null)
            {
                await BeforeSignOut();
            }
            if (FailSignOut)
            {
                throw new HttpRequestException("offline");
            }
        }

        public Task<LaunchReply> LaunchAsync(string accessToken, LaunchRequest request, CancellationToken cancellation = default)
        {
            LaunchAttempts.Add(accessToken);
            if (RejectNextAccess)
            {
                RejectNextAccess = false;
                return Task.FromException<LaunchReply>(new LauncherApiException("unauthorized", "Sign in again."));
            }
            LaunchedAccess = accessToken;
            return Task.FromResult(new LaunchReply("ticket", long.MaxValue, "manifest"));
        }

        public Task<IReadOnlyList<PilotReply>> PilotsAsync(string accessToken, CancellationToken cancellation = default)
        {
            PilotsCalls++;
            PilotsAccessToken = accessToken;
            return PendingPilots ?? Task.FromResult<IReadOnlyList<PilotReply>>(PilotsResult);
        }

        public void Dispose() { }
    }
}
