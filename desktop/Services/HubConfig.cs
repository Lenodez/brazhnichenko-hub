using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalAIHub.Services;

public sealed class HubConfigData
{
    public string LlmRoot { get; set; } = "";
    public string MediaRoot { get; set; } = "";
    public string StoriesRoot { get; set; } = "";

    // LLM tuning (0 = auto per model architecture)
    public string LlmBackendMode { get; set; } = "auto"; // auto | strata | llama
    public int LlmCtxSize { get; set; } = 0;
    public int LlmFitTargetMiB { get; set; } = 0;
    public double LlmTemperature { get; set; } = 1.0;
    public double LlmTopP { get; set; } = 0.95;
    public int LlmTopK { get; set; } = 20;
    public double LlmMinP { get; set; } = 0.0;
    public double LlmPresencePenalty { get; set; } = 1.5;
    public double LlmRepeatPenalty { get; set; } = 1.0;
    public double LlmDryMultiplier { get; set; } = 0.5;
    public int LlmReasoningBudget { get; set; } = 4096; // -1 = unlimited, 0 = disable thinking, >0 = max think tokens
    public int LlmIdleUnloadMinutes { get; set; } = 0; // 0 = disabled, >0 = auto-stop llama-server after idle minutes

    // ComfyUI / Video tuning
    public double WanShift { get; set; } = 5.0;
    public double WanSviHighLightningStrength { get; set; } = 0.85;
    public int WanSviTailFrames { get; set; } = 5;
    public string DefaultPhotoEngine { get; set; } = "flux3";
    public string DefaultVideoEngine { get; set; } = "wan14b_fp8";
    public string DirectorLlmFile { get; set; } = ""; // "" = auto (active LLM), or specific .gguf filename

    // Ports
    public int QwenPort { get; set; } = 18080;
    public int ClaudeBridgePort { get; set; } = 17842;
    public int ComfyPort { get; set; } = 8188;
    public int AssistantPort { get; set; } = 18082;

    // Auto-updater overrides (empty = built-in defaults)
    public string UpdateServerUrl { get; set; } = "";
    public string UpdateServerToken { get; set; } = "";
    public string UpdateCertSha256 { get; set; } = "";
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    // System Desktop Assistant (Safe-Tools overlay via global hotkey & tray icon)
    public bool DesktopAssistantEnabled { get; set; } = true;
    public string DesktopAssistantHotkey { get; set; } = "Alt+Space";
    public string DesktopAssistantModel { get; set; } = "";
    public string DesktopAssistantInputMode { get; set; } = "text"; // text | voice
    public bool DesktopAssistantAutoCaptureScreen { get; set; } = true;
    public bool DesktopAssistantAutoWebSearch { get; set; } = true;
    public bool DesktopAssistantAutoTts { get; set; } = false;
    public string AssistantNotesDir { get; set; } = ""; // Default: Documents\Notes
    public string DesktopSttModel { get; set; } = "gigaam-v2-ru"; // gigaam-v2-ru | parakeet-tdt-v3 | whisper
    public bool DesktopVoiceAutoStop { get; set; } = true; // Auto-stop mic on silence (~1.25s) like Android

    // Hybrid Web Search optional keys (free DuckDuckGo + Google News + Wikipedia works out of the box)
    public string WebSearchTavilyKey { get; set; } = "";
    public string WebSearchBraveKey { get; set; } = "";

    // UX state
    public bool FirstRunCompleted { get; set; } = false;
    public bool ShowFirstStartGuideOnLaunch { get; set; } = true;
    public bool EngineOpenWebUiOnStart { get; set; } = false; // Pure Engine / headless mode: don't pop browser WebUI unless opted in
    public string StrataEffort { get; set; } = "medium"; // off | low | medium | high | xhigh
    public bool StrataAntiLoop { get; set; } = true; // Soft anti-loop penalties + thinking budget cap for coding agents
    public bool StrataQwen4Loop { get; set; } = false; // Optional Qwen4 2-pass Looped Transformer adapter (147 MB)
    public string UiTheme { get; set; } = "industrial"; // industrial | warm_craft | daylight_paper | cinema_studio
}

public static class HubConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static HubConfigData? _current;

    public static string ConfigDir
    {
        get
        {
            string? envOverride = Environment.GetEnvironmentVariable("LOCALAIHUB_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(envOverride))
                return Path.GetFullPath(envOverride.Trim());

            if (OperatingSystem.IsMacOS())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "BrazhnichenkoHub");
            }
            if (OperatingSystem.IsLinux())
            {
                string xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? "";
                string baseDir = string.IsNullOrWhiteSpace(xdg)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
                    : xdg;
                return Path.Combine(baseDir, "BrazhnichenkoHub");
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LocalAIHub");
        }
    }

    public static void AtomicWriteText(string filePath, string content)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        string tmp = $"{filePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, filePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public static string? ReadAllTextShared(string filePath)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                return sr.ReadToEnd();
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    public static string ConfigFilePath => Path.Combine(ConfigDir, "config.json");

    public static string HfTokenCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".cache", "huggingface", "token");

    public static HubConfigData Current
    {
        get
        {
            _current ??= LoadOrCreate();
            return _current;
        }
    }

    public static void Reload() => _current = LoadOrCreate();

    public static void Save()
    {
        var diskCopy = CloneWithProtectedSecrets(Current);
        AtomicWriteText(ConfigFilePath, JsonSerializer.Serialize(diskCopy, JsonOpts));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(ConfigFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
    }

    /// <summary>
    /// Returns a shallow clone with API keys and auth tokens masked ("***") for safe
    /// exposure to MCP clients, logs, or external HTTP endpoints.
    /// </summary>
    public static HubConfigData SanitizeForExternalOutput(HubConfigData source)
    {
        var clone = CloneConfig(source);
        clone.WebSearchTavilyKey = MaskSecret(clone.WebSearchTavilyKey);
        clone.WebSearchBraveKey = MaskSecret(clone.WebSearchBraveKey);
        clone.UpdateServerToken = MaskSecret(clone.UpdateServerToken);
        return clone;
    }

    public static string MaskSecret(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : "***";

    private const string DpapiPrefix = "dpapi:";
    private static readonly byte[] SecretEntropy = Encoding.UTF8.GetBytes("BrazhnichenkoHub.ConfigSecrets.v1");

    public static string ProtectSecret(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext)) return "";
        string trimmed = plaintext.Trim();
        if (trimmed.StartsWith(DpapiPrefix, StringComparison.Ordinal)) return trimmed;
        if (!OperatingSystem.IsWindows()) return trimmed;

        try
        {
            byte[] plainBytes = Encoding.UTF8.GetBytes(trimmed);
            byte[]? protectedBytes = WindowsDpapiProtect(plainBytes, SecretEntropy);
            if (protectedBytes is { Length: > 0 })
                return DpapiPrefix + Convert.ToBase64String(protectedBytes);
        }
        catch { }
        return trimmed;
    }

    public static string UnprotectSecret(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return "";
        string trimmed = stored.Trim();
        if (!trimmed.StartsWith(DpapiPrefix, StringComparison.Ordinal)) return trimmed;
        if (!OperatingSystem.IsWindows()) return "";

        try
        {
            byte[] cipherBytes = Convert.FromBase64String(trimmed[DpapiPrefix.Length..]);
            byte[]? plainBytes = WindowsDpapiUnprotect(cipherBytes, SecretEntropy);
            if (plainBytes is not null)
                return Encoding.UTF8.GetString(plainBytes);
        }
        catch { }
        return "";
    }

    private static HubConfigData CloneConfig(HubConfigData src)
    {
        string json = JsonSerializer.Serialize(src);
        return JsonSerializer.Deserialize<HubConfigData>(json) ?? new HubConfigData();
    }

    private static HubConfigData CloneWithProtectedSecrets(HubConfigData src)
    {
        var clone = CloneConfig(src);
        clone.WebSearchTavilyKey = ProtectSecret(clone.WebSearchTavilyKey);
        clone.WebSearchBraveKey = ProtectSecret(clone.WebSearchBraveKey);
        clone.UpdateServerToken = ProtectSecret(clone.UpdateServerToken);
        return clone;
    }

    private static void DecryptSecretsInPlace(HubConfigData cfg)
    {
        cfg.WebSearchTavilyKey = UnprotectSecret(cfg.WebSearchTavilyKey);
        cfg.WebSearchBraveKey = UnprotectSecret(cfg.WebSearchBraveKey);
        cfg.UpdateServerToken = UnprotectSecret(cfg.UpdateServerToken);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private static byte[]? WindowsDpapiProtect(byte[] plain, byte[] entropy)
    {
        DATA_BLOB inBlob = default, entBlob = default, outBlob = default;
        try
        {
            inBlob = AllocBlob(plain);
            entBlob = AllocBlob(entropy);
            if (!CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return null;
            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeHGlobalBlob(inBlob);
            FreeHGlobalBlob(entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static byte[]? WindowsDpapiUnprotect(byte[] cipher, byte[] entropy)
    {
        DATA_BLOB inBlob = default, entBlob = default, outBlob = default;
        try
        {
            inBlob = AllocBlob(cipher);
            entBlob = AllocBlob(entropy);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob))
                return null;
            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeHGlobalBlob(inBlob);
            FreeHGlobalBlob(entBlob);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    private static DATA_BLOB AllocBlob(byte[] bytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DATA_BLOB { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeHGlobalBlob(DATA_BLOB blob)
    {
        if (blob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(blob.pbData);
    }

    private static HubConfigData LoadOrCreate()
    {
        bool fileAlreadyExisted = File.Exists(ConfigFilePath);
        HubConfigData? cfg = null;
        try
        {
            string? raw = ReadAllTextShared(ConfigFilePath);
            if (!string.IsNullOrWhiteSpace(raw))
                cfg = JsonSerializer.Deserialize<HubConfigData>(raw);
        }
        catch { }

        bool shouldCreateFile = !fileAlreadyExisted && cfg is null;
        cfg ??= new HubConfigData();
        DecryptSecretsInPlace(cfg);

        // Smart auto-detection: preserve existing D:\LocalLLM & D:\LocalMediaAI on Windows, else pick clean default
        if (string.IsNullOrWhiteSpace(cfg.LlmRoot))
        {
            cfg.LlmRoot = OperatingSystem.IsWindows() && Directory.Exists(@"D:\LocalLLM")
                ? @"D:\LocalLLM"
                : Path.Combine(PickDefaultDataRoot(), "LLM");
        }
        if (string.IsNullOrWhiteSpace(cfg.MediaRoot))
        {
            cfg.MediaRoot = OperatingSystem.IsWindows() && Directory.Exists(@"D:\LocalMediaAI")
                ? @"D:\LocalMediaAI"
                : Path.Combine(PickDefaultDataRoot(), "MediaAI");
        }
        if (string.IsNullOrWhiteSpace(cfg.StoriesRoot))
        {
            cfg.StoriesRoot = Path.Combine(cfg.MediaRoot, "Stories");
        }
        if (string.IsNullOrWhiteSpace(cfg.AssistantNotesDir))
        {
            cfg.AssistantNotesDir = DefaultAssistantNotesDir;
        }

        // Never clobber an existing config.json if it failed to read transiently (e.g. concurrent MCP access)
        if (shouldCreateFile)
        {
            try
            {
                AtomicWriteText(ConfigFilePath, JsonSerializer.Serialize(cfg, JsonOpts));
            }
            catch { }
        }

        return cfg;
    }

    private static string PickDefaultDataRoot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "BrazhnichenkoHub");
        }
        try
        {
            var d = new DriveInfo("D");
            if (d.IsReady && d.DriveType == DriveType.Fixed && d.AvailableFreeSpace > 30L * 1024 * 1024 * 1024)
                return @"D:\LocalAI";
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalAIHub", "Data");
    }

    // ---- Resolved universal paths ----
    public static string LlmRoot => Current.LlmRoot;
    public static string LlmModelsDir => Path.Combine(LlmRoot, "models");
    public static string LlmRuntimeDir => Path.Combine(LlmRoot, "runtime");
    public static string StrataRuntimeDir => Path.Combine(LlmRuntimeDir, "strata");
    public static string StrataDataDir => Path.Combine(LlmRoot, "strata-data");
    public static string LlmLogsDir => Path.Combine(LlmRoot, "logs");
    public static string LlmServerArgsPath => Path.Combine(LlmRoot, "server-args.json");
    public static string ActiveLlmFile => Path.Combine(LlmRoot, "active-model.txt");
    public static string DirectorContextPath => Path.Combine(LlmRoot, "media-director-context.md");
    public static string ClaudeBridgePath => Path.Combine(LlmRoot, "claude-bridge.cjs");
    public static string ClaudeConfigDir => Path.Combine(LlmRoot, "claude-config");

    public static string DefaultAssistantNotesDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Notes");

    public static string AssistantNotesDir =>
        string.IsNullOrWhiteSpace(Current.AssistantNotesDir) ? DefaultAssistantNotesDir : Current.AssistantNotesDir;

    public static string AssistantRemindersPath => Path.Combine(ConfigDir, "assistant-reminders.json");

    public static string MediaRoot => Current.MediaRoot;
    public static string StoriesRoot => Current.StoriesRoot;
    public static string MediaLogsDir => Path.Combine(MediaRoot, "logs");

    public static string ComfyRootDir
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return Path.Combine(MediaRoot, "ComfyUI");
            string portable = Path.Combine(MediaRoot, "ComfyUI_windows_portable", "ComfyUI");
            if (Directory.Exists(portable)) return portable;
            string direct = Path.Combine(MediaRoot, "ComfyUI");
            if (Directory.Exists(direct)) return direct;
            return portable;
        }
    }

    public static string ComfyModelsDir => Path.Combine(ComfyRootDir, "models");
    public static string ComfyOutputDir => Path.Combine(ComfyRootDir, "output");
    public static string ComfyCustomNodesDir => Path.Combine(ComfyRootDir, "custom_nodes");

    public static string VenvPythonPath
    {
        get
        {
            if (!OperatingSystem.IsWindows())
            {
                string[] unixCandidates =
                [
                    Path.Combine(ComfyRootDir, "venv", "bin", "python3"),
                    Path.Combine(MediaRoot, "venv", "bin", "python3"),
                    Path.Combine(ComfyRootDir, "venv", "bin", "python"),
                    Path.Combine(MediaRoot, "venv", "bin", "python")
                ];
                foreach (string c in unixCandidates)
                    if (File.Exists(c)) return c;
                return unixCandidates[0];
            }
            string venv1 = Path.Combine(MediaRoot, "venv", "Scripts", "python.exe");
            if (File.Exists(venv1)) return venv1;
            string venv2 = Path.Combine(ComfyRootDir, "venv", "Scripts", "python.exe");
            if (File.Exists(venv2)) return venv2;
            string emb = Path.Combine(MediaRoot, "ComfyUI_windows_portable", "python_embeded", "python.exe");
            if (File.Exists(emb)) return emb;
            return venv1;
        }
    }

    public static string MediaHelperPyPath
    {
        get
        {
            string inMedia = Path.Combine(MediaRoot, "story_media.py");
            if (File.Exists(inMedia)) return inMedia;
            string inApp = Path.Combine(AppContext.BaseDirectory, "story_media.py");
            if (File.Exists(inApp)) return inApp;
            return inMedia;
        }
    }

    public static string McpExePath
    {
        get
        {
            string binName = OperatingSystem.IsWindows() ? "LocalAIHub.Mcp.exe" : "LocalAIHub.Mcp";
            string beside = Path.Combine(AppContext.BaseDirectory, binName);
            if (File.Exists(beside)) return beside;
            string inHubApp = Path.Combine(MediaRoot, "LocalAIHub", "app", binName);
            if (File.Exists(inHubApp)) return inHubApp;
            return beside;
        }
    }

    public static string DataDriveLetter
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return "/";
            string root = Path.GetPathRoot(MediaRoot) ?? "C:\\";
            return root.Length > 0 ? root[..1].ToUpperInvariant() : "C";
        }
    }

    // ---- Hugging Face token helpers (shared with HF CLI cache) ----
    public static string? GetHuggingFaceToken()
    {
        string? env = Environment.GetEnvironmentVariable("HF_TOKEN") ?? Environment.GetEnvironmentVariable("HUGGING_FACE_HUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        try
        {
            if (File.Exists(HfTokenCachePath))
            {
                string t = File.ReadAllText(HfTokenCachePath, Encoding.UTF8).Trim();
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
        }
        catch { }
        return null;
    }

    public static void SaveHuggingFaceToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            try { if (File.Exists(HfTokenCachePath)) File.Delete(HfTokenCachePath); } catch { }
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(HfTokenCachePath)!);
        File.WriteAllText(HfTokenCachePath, token.Trim(), Encoding.UTF8);
    }

    public static string BuildClaudeDesktopMcpJson()
    {
        string mcpPath = McpExePath;
        var obj = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["local-ai-hub"] = new
                {
                    command = mcpPath,
                    args = Array.Empty<string>()
                }
            }
        };
        return JsonSerializer.Serialize(obj, JsonOpts);
    }
}
