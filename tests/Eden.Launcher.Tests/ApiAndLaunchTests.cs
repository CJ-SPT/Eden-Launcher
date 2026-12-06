using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eden.Launcher.Core;

namespace Eden.Launcher.Tests;

public sealed class ApiAndLaunchTests
{
    [Theory]
    [InlineData("http://example.com:26002")]
    [InlineData("https://name:password@example.com")]
    [InlineData("file:///C:/secret")]
    public void RemoteCredentialsRequireAnHttpsOrigin(string address) =>
        Assert.Throws<InvalidDataException>(() => new LauncherApiClient(address));

    [Fact]
    public void LegacyServerMetadataDefaultsToWorldReady()
    {
        const string json = """
            {"serverId":"eden","name":"Eden","apiVersion":2,"clientBuild":3662168,
             "gameAddress":"127.0.0.1:26000","gatewayAddress":"http://127.0.0.1:26001"}
            """;
        var reply = JsonSerializer.Deserialize<ServerReply>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(WorldStatus.Ready, reply!.WorldStatus);
        Assert.Null(reply.SetupUri("http://127.0.0.1:26002"));
        Assert.Null(reply.AdministrationUri("http://127.0.0.1:26002"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:26003/world/setup", false)]
    [InlineData("http://eden.example.com/world/setup", false)]
    [InlineData("file:///C:/world/setup", false)]
    [InlineData("https://user:secret@eden.example.com/world/setup", false)]
    [InlineData("https://eden.example.com:26003/world/setup", true)]
    public void AdministrationLinksFromRemoteServersRequirePublicHttps(string url, bool allowed)
    {
        ServerReply reply = new(
            "eden",
            "Eden",
            2,
            ClientBuild.Number,
            "eden.example.com:26000",
            "https://eden.example.com:26001",
            WorldStatus: WorldStatus.SetupRequired,
            WorldSetupUrl: url,
            AdministrationUrl: url
        );
        const string apiAddress = "https://eden.example.com:26002";
        Assert.Equal(allowed, reply.SetupUri(apiAddress) is not null);
        Assert.Equal(allowed, reply.AdministrationUri(apiAddress) is not null);
    }

    [Fact]
    public async Task NamedErrorsSurviveWithoutExposingTheResponseBody()
    {
        using var api = new LauncherApiClient(
            "http://127.0.0.1:26002",
            new Handler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = JsonContent.Create(new ApiError("invalid_credentials", "Invalid account name or password.")),
            })
        );
        var error = await Assert.ThrowsAsync<LauncherApiException>(() =>
            api.SignInAsync(new("user", "secret", false), TestContext.Current.CancellationToken)
        );
        Assert.Equal("invalid_credentials", error.Code);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public async Task UnsupportedServerBuildIsRejected()
    {
        using var api = new LauncherApiClient(
            "http://localhost:26002",
            new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ServerReply("test", "Test", 1, 1, "localhost:26000", "http://localhost:26001")),
            })
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => api.ServerAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PilotsAsyncCallsPilotsEndpointWithBearerToken()
    {
        string? capturedToken = null;
        using var api = new LauncherApiClient(
            "http://localhost:26002",
            new Handler(request =>
            {
                capturedToken = request.Headers.Authorization?.Parameter;
                Assert.Equal("/api/v1/accounts/current/pilots", request.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(
                        new[] { new PilotReply(1, "Ace", "Alpha", null), new PilotReply(2, "Nova", "Alpha", null) }
                    ),
                };
            })
        );
        var pilots = await api.PilotsAsync("access-token-123", TestContext.Current.CancellationToken);
        Assert.Equal("access-token-123", capturedToken);
        Assert.Equal(2, pilots.Count);
        Assert.Equal("Ace", pilots.ElementAt(0).Name);
        Assert.Equal("Nova", pilots.ElementAt(1).Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a URL")]
    [InlineData("/relative")]
    public async Task MalformedGatewayAddressesAreRejectedAsInvalidData(string? gateway)
    {
        using var api = new LauncherApiClient(
            "http://localhost:26002",
            new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ServerReply("test", "Test", 1, ClientBuild.Number, "localhost:26000", gateway!)),
            })
        );
        await Assert.ThrowsAsync<InvalidDataException>(() => api.ServerAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LaunchArgumentsPreservePathsAndIsolateAccountSettings()
    {
        string temporary = Directory.CreateTempSubdirectory("eden-launch-").FullName;
        try
        {
            string prefix = Path.Combine(temporary, "wine prefix");
            string root = Path.Combine(prefix, "drive_c", "Eden client");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(prefix, "system.reg"), "");
            File.WriteAllText(Path.Combine(prefix, "user.reg"), "");
            var server = new ServerReply("test-server", "Test", 1, ClientBuild.Number, "127.0.0.1:26100", "http://127.0.0.1:26101");
            var account = new SessionReply(1000003, "Pilot", "secret", 1, null);
            var start = ClientProcesses.CreateStartInfo(root, server, account, "ticket", "127.0.0.1:12345");
            Assert.False(start.UseShellExecute);
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal("wine", start.FileName);
                Assert.Equal(Path.Combine(root, "tq", "bin64", "exefile.exe"), start.ArgumentList[0]);
                Assert.Equal(prefix, start.Environment["WINEPREFIX"]);
            }
            else
            {
                Assert.Equal(Path.Combine(root, "tq", "bin64", "exefile.exe"), start.FileName);
            }
            Assert.Contains("/remotefilecachefolder=" + Path.Combine(root, "ResFiles"), start.ArgumentList);
            Assert.Contains("/port:26100", start.ArgumentList);
            Assert.Contains("/noCrashReportUpload", start.ArgumentList);
            Assert.Contains("/ssoToken=ticket", start.ArgumentList);
            Assert.Equal("127.0.0.1:12345", start.Environment["EVE_PUBLIC_GATEWAY_ADDRESS"]);
            Assert.DoesNotContain(start.ArgumentList, argument => argument.Contains("EdenDev", StringComparison.Ordinal));
            Assert.DoesNotContain(start.ArgumentList, argument => argument.StartsWith("/autoSelectCharacter=", StringComparison.Ordinal));
            var other = ClientProcesses.CreateStartInfo(root, server, account with { AccountId = 1000004 }, "ticket", "localhost:12345");
            Assert.NotEqual(
                start.ArgumentList.Single(arg => arg.StartsWith("/settingsprofile=", StringComparison.Ordinal)),
                other.ArgumentList.Single(arg => arg.StartsWith("/settingsprofile=", StringComparison.Ordinal))
            );
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public void LaunchArgumentsIncludeAutoSelectCharacterWhenPilotSlotIsSet()
    {
        string temporary = Directory.CreateTempSubdirectory("eden-launch-pilot-").FullName;
        try
        {
            string prefix = Path.Combine(temporary, "wine prefix");
            string root = Path.Combine(prefix, "drive_c", "Eden client");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(prefix, "system.reg"), "");
            File.WriteAllText(Path.Combine(prefix, "user.reg"), "");
            var server = new ServerReply("test-server", "Test", 1, ClientBuild.Number, "127.0.0.1:26100", "http://127.0.0.1:26101");
            var account = new SessionReply(1000003, "Pilot", "secret", 1, null);
            var start = ClientProcesses.CreateStartInfo(root, server, account, "ticket", "127.0.0.1:12345", pilotSlot: 1);
            Assert.Contains("/autoSelectCharacter=1", start.ArgumentList);
            var noPilot = ClientProcesses.CreateStartInfo(root, server, account, "ticket", "127.0.0.1:12345");
            Assert.DoesNotContain(noPilot.ArgumentList, argument => argument.StartsWith("/autoSelectCharacter=", StringComparison.Ordinal));
            var negative = ClientProcesses.CreateStartInfo(root, server, account, "ticket", "127.0.0.1:12345", pilotSlot: -1);
            Assert.DoesNotContain(
                negative.ArgumentList,
                argument => argument.StartsWith("/autoSelectCharacter=", StringComparison.Ordinal)
            );
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public void LaunchStartInfoCarriesAccountIdEnvironmentVariable()
    {
        string temporary = Directory.CreateTempSubdirectory("eden-launch-").FullName;
        try
        {
            string root = Path.Combine(temporary, "drive_c", "Eden client");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(temporary, "system.reg"), "");
            File.WriteAllText(Path.Combine(temporary, "user.reg"), "");
            var server = new ServerReply("test-server", "Test", 1, ClientBuild.Number, "127.0.0.1:26100", "http://127.0.0.1:26101");
            var account = new SessionReply(1000003, "Pilot", "secret", 1, null);
            var start = ClientProcesses.CreateStartInfo(root, server, account, "ticket", "127.0.0.1:12345");
            Assert.Equal(account.AccountId.ToString(), start.Environment["EDEN_ACCOUNT_ID"]);

            var other = ClientProcesses.CreateStartInfo(root, server, account with { AccountId = 1000004 }, "ticket", "127.0.0.1:12345");
            Assert.Equal("1000004", other.Environment["EDEN_ACCOUNT_ID"]);
            Assert.NotEqual(start.Environment["EDEN_ACCOUNT_ID"], other.Environment["EDEN_ACCOUNT_ID"]);
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public void WinePrefixResolverRequiresACompletePrefix()
    {
        Assert.Null(new WinePrefixResolver("").Resolve());

        string temporary = Directory.CreateTempSubdirectory("eden-prefix-").FullName;
        try
        {
            string client = Path.Combine(temporary, "drive_c", "Eden client");
            Directory.CreateDirectory(client);
            File.WriteAllText(Path.Combine(temporary, "system.reg"), "");

            Assert.Null(new WinePrefixResolver(client).Resolve());

            File.WriteAllText(Path.Combine(temporary, "user.reg"), "");
            Assert.Equal(OperatingSystem.IsLinux() ? temporary : null, new WinePrefixResolver(client).Resolve());
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public async Task RelayForwardsBytesAndClosesItsClientsOnDisposal()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var relay = new GatewayRelay(new Uri("http://" + endpoint));
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(relay.Address), timeout.Token);
        using var upstream = await listener.AcceptTcpClientAsync(timeout.Token);
        await client.GetStream().WriteAsync(new byte[] { 1, 2, 3 }, timeout.Token);
        byte[] received = new byte[3];
        await upstream.GetStream().ReadExactlyAsync(received, timeout.Token);
        Assert.Equal(new byte[] { 1, 2, 3 }, received);
        await upstream.GetStream().WriteAsync(new byte[] { 4 }, timeout.Token);
        byte[] reply = new byte[1];
        await client.GetStream().ReadExactlyAsync(reply, timeout.Token);
        Assert.Equal(4, reply[0]);
        await relay.DisposeAsync();
        Assert.Equal(0, await client.GetStream().ReadAsync(reply, timeout.Token));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
            Task.FromResult(respond(request));
    }
}
