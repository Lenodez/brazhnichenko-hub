using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class AppUpdateServiceTests
{
    private static int InvokeCompareVersions(string a, string b)
    {
        var method = typeof(AppUpdateService).GetMethod(
            "CompareVersions",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (int)method!.Invoke(null, [a, b])!;
    }

    [Fact]
    public void DefaultServerBaseUrl_MatchesExpectedEndpoint()
    {
        Assert.Equal("https://github.com/Lenodez/brazhnichenko-hub", AppUpdateService.DefaultServerBaseUrl);
    }

    [Fact]
    public void EffectiveServerBaseUrl_UsesDefaultWhenEmptyAndRespectsCustomOverride()
    {
        string prevUrl = HubConfig.Current.UpdateServerUrl;
        try
        {
            HubConfig.Current.UpdateServerUrl = "";
            Assert.Equal("https://github.com/Lenodez/brazhnichenko-hub", AppUpdateService.EffectiveServerBaseUrl);

            HubConfig.Current.UpdateServerUrl = "   ";
            Assert.Equal("https://github.com/Lenodez/brazhnichenko-hub", AppUpdateService.EffectiveServerBaseUrl);

            HubConfig.Current.UpdateServerUrl = "  https://updates.example.com:8443///  ";
            Assert.Equal("https://updates.example.com:8443", AppUpdateService.EffectiveServerBaseUrl);
        }
        finally
        {
            HubConfig.Current.UpdateServerUrl = prevUrl;
        }
    }

    [Fact]
    public void CurrentVersion_HasValidThreePartFormat()
    {
        string ver = AppUpdateService.CurrentVersion;
        Assert.False(string.IsNullOrWhiteSpace(ver));
        Assert.True(Version.TryParse(ver, out var parsed), $"CurrentVersion '{ver}' is not a valid Version");
        Assert.True(parsed!.Major >= 1);
    }

    [Theory]
    [InlineData("2.4.0", "2.3.1", 1)]
    [InlineData("2.3.2", "2.3.1", 1)]
    [InlineData("3.0.0", "2.9.9", 1)]
    [InlineData("v2.4.0", "2.3.1", 1)]
    [InlineData("V2.4", "2.3.1", 1)]
    [InlineData("2.3.1", "2.3.1", 0)]
    [InlineData("v2.3.1", "2.3.1", 0)]
    [InlineData("2.3", "2.3.0", 0)]
    [InlineData("2.3.0", "2.3.1", -1)]
    [InlineData("1.9.9", "2.3.1", -1)]
    [InlineData("not-a-version", "2.3.1", -1)]
    public void CompareVersions_HandlesSemverPrefixesTwoPartAndInvalidStrings(string a, string b, int expectedSign)
    {
        int cmp = InvokeCompareVersions(a, b);
        Assert.Equal(expectedSign, Math.Sign(cmp));
    }

    [Fact]
    public async Task CheckForUpdateAsync_DetectsNewerVersionAndResolvesRelativeUrl()
    {
        string payload = """
        {
          "version": "99.1.0",
          "notes": "Big test release",
          "url": "/releases/LocalAIHub-Setup-99.1.0.exe",
          "sha256": "ABCDEF123456",
          "size_bytes": 12345678,
          "published_at": "2026-11-24T00:00:00Z"
        }
        """;

        string prevUrl = HubConfig.Current.UpdateServerUrl;
        using var server = new SingleResponseHttpServer(payload);
        try
        {
            HubConfig.Current.UpdateServerUrl = server.BaseUrl;
            var svc = new AppUpdateService();
            var result = await svc.CheckForUpdateAsync();

            Assert.True(result.Success, result.ErrorMessage);
            Assert.True(result.HasUpdate);
            Assert.Equal("99.1.0", result.LatestVersion);
            Assert.Equal("Big test release", result.Notes);
            Assert.Equal($"{server.BaseUrl}/releases/LocalAIHub-Setup-99.1.0.exe", result.DownloadUrl);
            Assert.Equal("ABCDEF123456", result.Sha256);
            Assert.Equal(12345678, result.SizeBytes);
        }
        finally
        {
            HubConfig.Current.UpdateServerUrl = prevUrl;
        }
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReportsNoUpdateWhenServerVersionIsOlder()
    {
        string payload = """
        {
          "version": "0.1.0",
          "notes": "Old release",
          "url": "https://example.com/old.exe"
        }
        """;

        string prevUrl = HubConfig.Current.UpdateServerUrl;
        using var server = new SingleResponseHttpServer(payload);
        try
        {
            HubConfig.Current.UpdateServerUrl = server.BaseUrl;
            var svc = new AppUpdateService();
            var result = await svc.CheckForUpdateAsync();

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(result.HasUpdate);
            Assert.Equal("0.1.0", result.LatestVersion);
        }
        finally
        {
            HubConfig.Current.UpdateServerUrl = prevUrl;
        }
    }

    /// <summary>
    /// Minimal loopback TCP HTTP server requiring zero Windows URL ACL permissions.
    /// </summary>
    private sealed class SingleResponseHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _serveTask;

        public string BaseUrl { get; }

        public SingleResponseHttpServer(string jsonBody)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";

            _serveTask = Task.Run(async () =>
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();
                    byte[] reqBuf = new byte[4096];
                    _ = await stream.ReadAsync(reqBuf);

                    byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                    string headers =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
                    await stream.WriteAsync(headerBytes);
                    await stream.WriteAsync(bodyBytes);
                    await stream.FlushAsync();
                }
                catch
                {
                    // Listener stopped during dispose
                }
            });
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _serveTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
