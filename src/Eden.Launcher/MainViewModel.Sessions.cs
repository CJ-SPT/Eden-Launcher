using Eden.Launcher.Core;

namespace Eden.Launcher;

public partial class MainViewModel
{
    private readonly Dictionary<string, Task<SessionReply?>> _pendingRefreshes = [];
    private CancellationTokenSource? _pilotLoadCancellation;
    private Task _pilotLoad = Task.CompletedTask;

    private void StartPilotLoad(SavedAccount account, string accessToken)
    {
        CancelPilotLoad();
        var cancellation = new CancellationTokenSource();
        _pilotLoadCancellation = cancellation;
        _pilotLoad = LoadPilotsAsync(account, ApiAddress, CertificateAuthorityPath.Trim(), accessToken, cancellation);
    }

    private void CancelPilotLoad()
    {
        var cancellation = _pilotLoadCancellation;
        _pilotLoadCancellation = null;
        _pilotLoad = Task.CompletedTask;
        cancellation?.Cancel();
    }

    private async Task LoadPilotsAsync(
        SavedAccount account,
        string address,
        string authority,
        string accessToken,
        CancellationTokenSource cancellation
    )
    {
        try
        {
            using var api = _apiFactory(address, authority);
            var pilots = await api.PilotsAsync(accessToken, cancellation.Token);
            if (!cancellation.IsCancellationRequested && (!account.HasLoadedRoster || !account.Pilots.SequenceEqual(pilots)))
            {
                account.Pilots = pilots;
            }
        }
        catch (Exception error) when (error is OperationCanceledException || IsOperationError(error))
        {
            // Keep the last roster when the server cannot refresh it.
        }
        finally
        {
            if (ReferenceEquals(_pilotLoadCancellation, cancellation))
            {
                _pilotLoadCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private async Task RestoreRememberedSessionAsync(CancellationToken cancellation)
    {
        if (!WorldReady || IsSignedIn)
        {
            return;
        }
        string address = ApiAddress;
        string name = UserName;
        var account = Accounts.FirstOrDefault(saved => string.Equals(saved.UserName, name, StringComparison.OrdinalIgnoreCase));
        try
        {
            var session = await RefreshRememberedSessionAsync(address, name, account?.AccountId, cancellation);
            if (session is not null && ApiAddress == address && UserName == name)
            {
                await AcceptSessionAsync(session);
                Status = "Welcome back. Your account is ready.";
            }
        }
        catch (LauncherApiException error) when (error.Code == "unauthorized" && ApiAddress == address && UserName == name)
        {
            ShowSignIn(name);
            Status = "Your remembered sign-in expired. Sign in again.";
        }
    }

    private void ShowSignIn(string name)
    {
        _accountBeforeAdd = null;
        _session = null;
        _sessionAddress = null;
        IsSignedIn = false;
        UserName = name;
        CreateAccount = false;
        ShowAccountDialog = true;
        AccountStatus = "Sign in to " + name;
    }

    private void SaveSession(string address, SessionReply session)
    {
        _credentials.Write(address, session.UserName, session.RefreshToken);
        _sessions[address + "\n" + session.AccountId] = session;
        if (_sessionAddress == address && _session?.AccountId == session.AccountId)
        {
            _session = session;
        }
    }

    private static string RefreshKey(string address, string name) =>
        LauncherApiClient.ParseEndpoint(address).AbsoluteUri.TrimEnd('/') + "\n" + name.Trim().ToUpperInvariant();

    private void ForgetPendingRefresh(string address, string name) => _pendingRefreshes.Remove(RefreshKey(address, name));

    private async Task<SessionReply?> RefreshRememberedSessionAsync(
        string address,
        string name,
        long? accountId,
        CancellationToken cancellation
    )
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        string key = RefreshKey(address, name);
        if (!_pendingRefreshes.TryGetValue(key, out var pending))
        {
            var completion = new TaskCompletionSource<SessionReply?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = completion.Task;
            _pendingRefreshes.Add(key, pending);
            // A refresh rotates the token. Let it finish once even if the account selection moves on.
            _ = CompleteRefreshAsync(address, name, accountId, key, completion);
        }
        var session = await pending.WaitAsync(cancellation);
        if (session is not null && accountId is { } expected && session.AccountId != expected)
        {
            throw new InvalidDataException("Remembered sign-in belongs to another account. Sign in again.");
        }
        return session;
    }

    private async Task CompleteRefreshAsync(
        string address,
        string name,
        long? accountId,
        string key,
        TaskCompletionSource<SessionReply?> completion
    )
    {
        bool StillPending() => _pendingRefreshes.GetValueOrDefault(key) == completion.Task;
        try
        {
            if (_credentials.Read(address, name) is not { } refresh)
            {
                completion.SetResult(null);
                return;
            }
            using var api = _apiFactory(address, CertificateAuthorityPath.Trim());
            SessionReply session;
            try
            {
                session = await api.RefreshAsync(refresh);
            }
            catch (LauncherApiException error) when (error.Code == "unauthorized" && StillPending())
            {
                _credentials.Write(address, name, null);
                if (accountId is { } id)
                {
                    _sessions.Remove(address + "\n" + id);
                }
                throw;
            }
            if (!StillPending())
            {
                completion.SetResult(null);
                return;
            }
            if (accountId is { } expected && session.AccountId != expected)
            {
                throw new InvalidDataException("Remembered sign-in belongs to another account. Sign in again.");
            }
            SaveSession(address, session);
            completion.SetResult(session);
        }
        catch (Exception error)
        {
            completion.SetException(error);
            _ = completion.Task.Exception;
        }
        finally
        {
            if (StillPending())
            {
                _pendingRefreshes.Remove(key);
            }
        }
    }

    private async Task<(SessionReply Session, LaunchReply Launch)?> RequestLaunchAsync(
        ILauncherApiClient api,
        string address,
        SavedAccount account,
        SessionReply? session,
        LaunchRequest request,
        CancellationToken cancellation
    )
    {
        if (session is not null && session.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + SessionRefreshLeadSeconds)
        {
            try
            {
                return (session, await api.LaunchAsync(session.AccessToken, request, cancellation));
            }
            catch (LauncherApiException error) when (error.Code == "unauthorized")
            {
                _sessions.Remove(address + "\n" + account.AccountId);
            }
        }
        SessionReply? renewed;
        try
        {
            renewed = await RefreshRememberedSessionAsync(address, account.UserName, account.AccountId, cancellation);
        }
        catch (LauncherApiException error) when (error.Code == "unauthorized")
        {
            return null;
        }
        if (renewed is null)
        {
            return null;
        }
        return (renewed, await api.LaunchAsync(renewed.AccessToken, request, cancellation));
    }
}
