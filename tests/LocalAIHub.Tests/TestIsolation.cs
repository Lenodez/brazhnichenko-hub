using System.Reflection;
using System.Runtime.CompilerServices;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

/// <summary>
/// Redirects HubConfig.ConfigDir to an isolated temporary directory for the entire test process
/// so running dotnet test never reads, modifies, or deletes the user's real %LocalAppData%\LocalAIHub\ profile.
/// </summary>
internal static class TestProcessIsolation
{
    private static string? _isolatedDir;

    [ModuleInitializer]
    internal static void Init()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LOCALAIHUB_CONFIG_DIR")))
            return;

        _isolatedDir = Path.Combine(Path.GetTempPath(), $"LocalAIHubTests_Cfg_{Environment.ProcessId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_isolatedDir);
        Environment.SetEnvironmentVariable("LOCALAIHUB_CONFIG_DIR", _isolatedDir);
        HubConfig.Reload();

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (!string.IsNullOrEmpty(_isolatedDir) && Directory.Exists(_isolatedDir))
                    Directory.Delete(_isolatedDir, recursive: true);
            }
            catch { }
        };
    }
}

/// <summary>
/// Serializes all tests that touch files under HubConfig.ConfigDir or HubConfig.Current
/// so parallel xUnit workers never race on shared config/store files.
/// </summary>
[CollectionDefinition("ConfigDirSequential", DisableParallelization = true)]
public sealed class ConfigDirSequentialCollection;

/// <summary>
/// Snapshots a file under HubConfig.ConfigDir before a test, optionally clears it
/// for clean isolation, and restores exact original bytes (or deletes it if it did not exist)
/// on Dispose so the user's real %LocalAppData%\LocalAIHub\ data is never corrupted.
/// </summary>
internal sealed class ConfigFileBackupScope : IDisposable
{
    private readonly string _filePath;
    private readonly byte[]? _originalBytes;
    private readonly bool _existed;
    private readonly Action? _onBeforeAndAfter;

    public ConfigFileBackupScope(string filePath, bool clearForTest = true, Action? onBeforeAndAfter = null)
    {
        _filePath = filePath;
        _onBeforeAndAfter = onBeforeAndAfter;

        if (File.Exists(_filePath))
        {
            _existed = true;
            _originalBytes = File.ReadAllBytes(_filePath);
            if (clearForTest)
                File.Delete(_filePath);
        }
        else
        {
            _existed = false;
            _originalBytes = null;
        }

        _onBeforeAndAfter?.Invoke();
    }

    public void Dispose()
    {
        try
        {
            if (_existed && _originalBytes is not null)
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(_filePath, _originalBytes);
            }
            else if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }
        finally
        {
            _onBeforeAndAfter?.Invoke();
        }
    }

    public static void ResetGalleryFavoritesCache()
    {
        var field = typeof(GalleryFavoritesStore).GetField("_favorites", BindingFlags.NonPublic | BindingFlags.Static);
        field?.SetValue(null, null);
    }
}

/// <summary>
/// Isolated temporary directory automatically cleaned up on Dispose.
/// </summary>
internal sealed class TempDirScope : IDisposable
{
    public string DirPath { get; }

    public TempDirScope(string prefix = "LocalAIHubTests")
    {
        DirPath = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirPath);
    }

    public string FilePath(string relativeName) => Path.Combine(DirPath, relativeName);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DirPath))
                Directory.Delete(DirPath, recursive: true);
        }
        catch
        {
            // Ignore cleanup lock races in temp directory
        }
    }
}
