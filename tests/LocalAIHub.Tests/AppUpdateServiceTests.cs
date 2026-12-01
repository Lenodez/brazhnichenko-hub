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
            AppUpdateService.AllowLoopbackHttpForTests = true;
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
            AppUpdateService.AllowLoopbackHttpForTests = false;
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
            AppUpdateService.AllowLoopbackHttpForTests = true;
            HubConfig.Current.UpdateServerUrl = server.BaseUrl;
            var svc = new AppUpdateService();
            var result = await svc.CheckForUpdateAsync();

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(result.HasUpdate);
            Assert.Equal("0.1.0", result.LatestVersion);
        }
        finally
        {
            AppUpdateService.AllowLoopbackHttpForTests = false;
            HubConfig.Current.UpdateServerUrl = prevUrl;
        }
    }

    [Fact]
    public async Task UpdaterSecurity_RejectsHttpSpoofedGitHubAndMissingOrInvalidSha256()
    {
        // Spoofed GitHub URLs must NOT be treated as GitHub mode
        Assert.False(AppUpdateService.IsGitHubMode("https://evil.example/github.com/Lenodez/brazhnichenko-hub"));
        Assert.False(AppUpdateService.IsGitHubMode("http://github.com/Lenodez/brazhnichenko-hub"));
        Assert.True(AppUpdateService.IsGitHubMode("https://github.com/Lenodez/brazhnichenko-hub"));
        Assert.True(AppUpdateService.IsGitHubMode("https://api.github.com/repos/Lenodez/brazhnichenko-hub/releases/latest"));

        // Production rejects non-HTTPS URLs
        Assert.Throws<InvalidOperationException>(() => AppUpdateService.ValidateUpdateUrl("http://updates.example.com/setup.exe"));
        Assert.Throws<InvalidOperationException>(() => AppUpdateService.ValidateUpdateUrl("http://127.0.0.1:8080/setup.exe"));
        AppUpdateService.ValidateUpdateUrl("https://github.com/Lenodez/brazhnichenko-hub");

        // DownloadAndVerifyInstallerAsync MUST refuse missing or malformed SHA-256
        var svc = new AppUpdateService();
        var missingHashInfo = new UpdateCheckResult(
            true, true, "5.4.3", "5.4.4", "notes",
            "https://github.com/Lenodez/brazhnichenko-hub/releases/download/v5.4.4/Setup.exe",
            Sha256: "", SizeBytes: 100, PublishedAt: "");
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DownloadAndVerifyInstallerAsync(missingHashInfo));

        // DownloadAndVerifyInstallerAsync verifies actual SHA-256 and deletes tampered files
        byte[] binaryPayload = Encoding.UTF8.GetBytes("MOCK-INSTALLER-PAYLOAD-FOR-SHA256-TEST");
        string goodSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(binaryPayload));
        string badSha = new string('0', 64);

        using var goodSrv = new SingleResponseHttpServer(Encoding.UTF8.GetString(binaryPayload));
        using var badSrv = new SingleResponseHttpServer(Encoding.UTF8.GetString(binaryPayload));
        try
        {
            AppUpdateService.AllowLoopbackHttpForTests = true;
            var okInfo = new UpdateCheckResult(true, true, "5.4.3", "99.9.1", "", $"{goodSrv.BaseUrl}/setup.exe", goodSha, binaryPayload.Length, "");
            string downloaded = await svc.DownloadAndVerifyInstallerAsync(okInfo);
            Assert.True(File.Exists(downloaded));
            Assert.Equal(binaryPayload, await File.ReadAllBytesAsync(downloaded));

            var tamperedInfo = new UpdateCheckResult(true, true, "5.4.3", "99.9.2", "", $"{badSrv.BaseUrl}/setup.exe", badSha, binaryPayload.Length, "");
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DownloadAndVerifyInstallerAsync(tamperedInfo));
            string tamperedPart = Path.Combine(HubConfig.ConfigDir, "updates", "BrazhnichenkoHub-Setup-99.9.2.exe.part");
            Assert.False(File.Exists(tamperedPart));
        }
        finally
        {
            AppUpdateService.AllowLoopbackHttpForTests = false;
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
