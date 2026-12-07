using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LocalAIHub.Services;

public sealed record ServiceDefinition(
    string Id,
    string Name,
    string Category,
    string Description,
    int Port,
    string Url,
    string HealthUrl,
    string Folder,
    string? OutputFolder,
    string[] LogFiles,
    int[] StopPorts,
    bool UsesGpu
);

public sealed record GpuMetrics(string Name, int VramUsedMiB, int VramTotalMiB, int UtilPct, double TempC);
public sealed record SystemMetrics(GpuMetrics? Gpu, double RamUsedGB, double RamTotalGB, double DiskFreeDGB);
public sealed record ModelEntry(string Category, string Name, double SizeGB, string Purpose, string FullPath);
public sealed record LlmModelOption(string FileName, string DisplayName, string FullPath);
public sealed record PreloadLlmResult(bool IsReady, string ModelFile, bool HasVision, string Status);

public sealed class GeneratedScenarioStage
{
    public int Index { get; set; }
    public string Prompt { get; set; } = "";
    public string BridgePrompt { get; set; } = "";
    public string RefMode { get; set; } = "svi_pro";
    public bool UseAnchorRef { get; set; } = true;
    public bool UsePrevRef { get; set; } = false;
    public string NoteRu { get; set; } = "";
}

public sealed class GeneratedStoryScenario
{
    public string Kind { get; set; } = "video_wan"; // video_wan | video_ltx | photo_story
    public string TitleRu { get; set; } = "";
    public string StyleLock { get; set; } = "";
    public string CharacterLock { get; set; } = "";
    public string EnvironmentLock { get; set; } = "";
    public string NegativePrompt { get; set; } = "";
    public string Engine { get; set; } = "wan14b_fp8";
    public string Size { get; set; } = "832x480";
    public int DurationSec { get; set; } = 4;
    public bool UseStarterFrame { get; set; } = true;
    public string StarterEngine { get; set; } = "flux3";
    public string StarterPrompt { get; set; } = "";
    public List<GeneratedScenarioStage> Stages { get; set; } = [];
}

public sealed class AiServiceManager
{
    private static readonly HttpClient LongHttp = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1500) };
    private readonly SemaphoreSlim _llmLifecycleLock = new(1, 1);
    private string? _lastStartedQwenModel;
    private string _lastStartedLlmEngine = "llama"; // "llama" | "strata"
    private volatile string? _currentLlmStartStatus;

    public string ActiveLlmEngine => _lastStartedLlmEngine;
    public bool IsLlmStarting => _llmLifecycleLock.CurrentCount == 0;
    public event Action<string>? LlmStartupProgress;

    public IReadOnlyList<ServiceDefinition> Services =>
    [
        new(
            Id: "qwen",
            Name: "Локальная LLM (llama.cpp / Strata)",
            Category: "LLM",
            Description: "Локальная языковая модель (OpenAI & Anthropic API, llama.cpp + Strata MoE Engine)",
            Port: HubConfig.Current.QwenPort,
            Url: $"http://127.0.0.1:{HubConfig.Current.QwenPort}",
            HealthUrl: $"http://127.0.0.1:{HubConfig.Current.QwenPort}/health",
            Folder: HubConfig.LlmRoot,
            OutputFolder: null,
            LogFiles: [
                Path.Combine(HubConfig.LlmLogsDir, "server.err.log"),
                Path.Combine(HubConfig.LlmLogsDir, "server.out.log"),
                Path.Combine(HubConfig.LlmLogsDir, "strata.out.log"),
                Path.Combine(HubConfig.LlmLogsDir, "strata.err.log")
            ],
            StopPorts: [HubConfig.Current.QwenPort],
            UsesGpu: true
        ),
        new(
            Id: "claude",
            Name: "Claude Desktop + локальная LLM",
            Category: "LLM",
            Description: "Claude Desktop через локальный адаптер (профиль coding, 20 инструментов)",
            Port: HubConfig.Current.ClaudeBridgePort,
            Url: $"http://127.0.0.1:{HubConfig.Current.ClaudeBridgePort}/health",
            HealthUrl: $"http://127.0.0.1:{HubConfig.Current.ClaudeBridgePort}/health",
            Folder: HubConfig.LlmRoot,
            OutputFolder: null,
            LogFiles: [Path.Combine(HubConfig.LlmLogsDir, "claude-bridge-status.json"), Path.Combine(HubConfig.LlmLogsDir, "claude-bridge.err.log")],
            StopPorts: [HubConfig.Current.QwenPort],
            UsesGpu: true
        ),
        new(
            Id: "comfyui",
            Name: "ComfyUI (Движок фото и видео)",
            Category: "Media",
            Description: "Бэкенд для Студии, Фото- и Видео-историй (Z-Image, FLUX 3, Qwen 2.1, Wan 2.2 FP8, LTX-2.5)",
            Port: HubConfig.Current.ComfyPort,
            Url: $"http://127.0.0.1:{HubConfig.Current.ComfyPort}",
            HealthUrl: $"http://127.0.0.1:{HubConfig.Current.ComfyPort}/system_stats",
            Folder: HubConfig.MediaRoot,
            OutputFolder: HubConfig.ComfyOutputDir,
            LogFiles: [Path.Combine(HubConfig.MediaLogsDir, "comfy.err.log"), Path.Combine(HubConfig.MediaLogsDir, "comfy.out.log")],
            StopPorts: [HubConfig.Current.ComfyPort],
            UsesGpu: true
        ),
    ];

    public ServiceDefinition GetService(string id) => Services.First(s => s.Id == id);

    public async Task<bool> IsRunningAsync(ServiceDefinition svc)
    {
        try
        {
            using var resp = await Http.GetAsync(svc.HealthUrl);
            if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 400)
                return true;

            // Strata exposes OpenAI /v1/models even if /health returns 404
            if (svc.Id == "qwen")
            {
                using var modelsResp = await Http.GetAsync($"{svc.Url}/v1/models");
                return modelsResp.IsSuccessStatusCode;
            }
            return (int)resp.StatusCode < 500;
        }
        catch
        {
            return false;
        }
    }

    public async Task<Dictionary<string, bool>> GetAllStatusesAsync()
    {
        var tasks = Services.Select(async s => (s.Id, Running: await IsRunningAsync(s))).ToArray();
        var results = await Task.WhenAll(tasks);
        return results.ToDictionary(r => r.Id, r => r.Running);
    }

    public async Task<SystemMetrics> GetSystemMetricsAsync()
    {
        var gpuTask = QueryGpuAsync();
        var (ramUsed, ramTotal) = QueryRam();
        double diskFreeD = 0;
        try
        {
            diskFreeD = Math.Round(new DriveInfo(HubConfig.DataDriveLetter).AvailableFreeSpace / (1024.0 * 1024 * 1024), 1);
        }
        catch { }

        return new SystemMetrics(await gpuTask, ramUsed, ramTotal, diskFreeD);
    }

    public async Task SwitchAndStartAsync(string serviceId, Action<string>? onProgress = null)
    {
        var conflicts = new[] { "qwen", "comfyui" }
            .Where(id => id != serviceId && !(serviceId == "claude" && id == "qwen"));

        foreach (var conflictId in conflicts)
        {
            var svc = GetService(conflictId);
            if (await IsRunningAsync(svc))
            {
                onProgress?.Invoke($"Остановка {svc.Name} для освобождения GPU...");
                await StopServiceAsync(conflictId);
            }
        }

        await StartServiceAsync(serviceId, onProgress);
    }

    public async Task StartServiceAsync(string serviceId, Action<string>? onProgress = null)
    {
        switch (serviceId)
        {
            case "qwen":
                await StartQwenAsync(onProgress);
                break;
            case "claude":
                await StartClaudeAsync(onProgress);
                break;
            case "comfyui":
                await StartComfyAsync(onProgress);
                break;
            default:
                throw new ArgumentException($"Неизвестный сервис: {serviceId}");
        }
    }

    public async Task StopServiceAsync(string serviceId)
    {
        if (serviceId is "qwen" or "claude" && RuntimeInstaller.IsStrataInstalled())
        {
            await TryGracefulStopStrataAsync();
        }

        await Task.Run(() =>
        {
            var svc = GetService(serviceId);
            KillListeningPids(svc.StopPorts);

            if (serviceId is "qwen" or "claude")
            {
                foreach (string procName in new[] { "llama-server", "strata-engine", "strata-inkling", "strata-server" })
                {
                    foreach (var p in Process.GetProcessesByName(procName))
                    {
                        try { p.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
        });

        // Give OS a moment to release GPU VRAM and sockets
        await Task.Delay(700);
    }

    private static async Task TryGracefulStopStrataAsync()
    {
        try
        {
            var (exe, script) = RuntimeInstaller.FindStrataEntrypoint();
            if (string.IsNullOrEmpty(exe)) return;

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(string.IsNullOrEmpty(script) ? exe : script)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrEmpty(script)) psi.ArgumentList.Add(script);
            psi.ArgumentList.Add("launch");
            psi.ArgumentList.Add("--stop");
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(HubConfig.StrataDataDir);
            ApplyStrataEnv(psi);

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                try { await proc.WaitForExitAsync(cts.Token); } catch { try { proc.Kill(entireProcessTree: true); } catch { } }
            }
        }
        catch { }
    }

    public static void ApplyStrataEnv(ProcessStartInfo psi)
    {
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONNOUSERSITE"] = "1";
        psi.Environment["PYTHONHOME"] = "";
        psi.Environment["PYTHONPATH"] = "";
        psi.Environment["STRATA_DATA_DIR"] = HubConfig.StrataDataDir;
    }

    public async Task StopAllGpuAsync()
    {
        SherpaDesktopSttEngine.UnloadCachedModel();
        await HubAssistantService.StopAssistantServerAsync();
        foreach (var id in new[] { "qwen", "comfyui" })
        {
            await StopServiceAsync(id);
        }
    }

    private static string ActiveLlmFile => HubConfig.ActiveLlmFile;

    public string? FindMatchingMmprojForModel(string? modelFileName)
    {
        try
        {
            string dir = HubConfig.LlmModelsDir;
            if (string.IsNullOrWhiteSpace(modelFileName) || !Directory.Exists(dir)) return null;

            var mmprojs = Directory.GetFiles(dir, "*.gguf", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f).Contains("mmproj", StringComparison.OrdinalIgnoreCase))
                .ToList();
            return MatchMmprojPath(modelFileName, mmprojs);
        }
        catch { return null; }
    }

    public static string? MatchMmprojPath(string? modelFileName, IReadOnlyList<string> mmprojPaths)
    {
        if (string.IsNullOrWhiteSpace(modelFileName) || mmprojPaths.Count == 0) return null;

        string stem = Path.GetFileNameWithoutExtension(modelFileName).ToLowerInvariant();
        string[] tokens = stem.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2
                && !t.StartsWith("q4") && !t.StartsWith("q5") && !t.StartsWith("q6") && !t.StartsWith("q8")
                && !t.StartsWith("iq") && !t.StartsWith("ud") && t != "instruct" && t != "it" && t != "gguf")
            .ToArray();

        // Family guard: never pair an mmproj belonging to a different model family or parameter size
        string[] familyTokens = ["gemma", "qwen", "llama", "mistral", "minicpm", "llava", "pixtral", "internvl", "phi", "deepseek", "glm"];
        string? modelFamily = familyTokens.FirstOrDefault(f => stem.Contains(f, StringComparison.Ordinal));
        var modelSizeMatch = System.Text.RegularExpressions.Regex.Match(stem, @"(?<![a-z0-9])(\d+(?:\.\d+)?b)(?![a-z0-9])");
        string? modelSizeTok = modelSizeMatch.Success ? modelSizeMatch.Groups[1].Value : null;

        string? best = null;
        int bestScore = 0;
        foreach (string mp in mmprojPaths)
        {
            string mpName = Path.GetFileNameWithoutExtension(mp).ToLowerInvariant();
            string? mpFamily = familyTokens.FirstOrDefault(f => mpName.Contains(f, StringComparison.Ordinal));
            if (modelFamily is not null && mpFamily is not null && modelFamily != mpFamily)
                continue;
            if (modelFamily is null && mpFamily is not null)
                continue;

            var mpSizeMatch = System.Text.RegularExpressions.Regex.Match(mpName, @"(?<![a-z0-9])(\d+(?:\.\d+)?b)(?![a-z0-9])");
            if (modelSizeTok is not null && mpSizeMatch.Success && mpSizeMatch.Groups[1].Value != modelSizeTok)
                continue;

            // Qwen3 text-only models (without "vl" or "3.6" vision) must not match a Qwen2.5-VL or Qwen3-VL mmproj
            bool mpIsVl = mpName.Contains("-vl") || mpName.Contains("vl-");
            bool modelIsVl = stem.Contains("-vl") || stem.Contains("vl-");
            if (mpIsVl != modelIsVl)
                continue;

            // Keep Qwen4 vision projectors strictly paired with Qwen4 models (never cross-pair Qwen3.6 <-> Qwen4)
            bool mpIsQwen4 = mpName.Contains("qwen4", StringComparison.Ordinal);
            bool modelIsQwen4 = stem.Contains("qwen4", StringComparison.Ordinal);
            if (mpIsQwen4 != modelIsQwen4)
                continue;

            int score = tokens.Count(t => mpName.Contains(t, StringComparison.Ordinal));
            if (score > bestScore)
            {
                bestScore = score;
                best = mp;
            }
        }
        return bestScore >= 2 || (bestScore == 1 && modelFamily is not null) ? best : null;
    }

    public static bool IsStrataOnlyFile(string fileName) =>
        !string.IsNullOrWhiteSpace(fileName) &&
        fileName.EndsWith(".strata", StringComparison.OrdinalIgnoreCase);

    public static bool IsStrataCompatibleModelFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (IsStrataOnlyFile(fileName)) return true;
        string lower = fileName.ToLowerInvariant();
        return lower.Contains("inkling-2-mini")
            || lower.Contains("inkling2-mini")
            || lower.Contains("qwen4-35b-a3b")
            || lower.Contains("qwen3.8-flash-next")
            || lower.Contains("qwen3.6-35b-a3b")
            || lower.Contains("ornith-1.5-35b")
            || lower.Contains("hy4-flash");
    }

    public static bool ModelPrefersStrataByDefault(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (IsStrataOnlyFile(fileName)) return true;
        string lower = fileName.ToLowerInvariant();
        return lower.Contains("inkling-2-mini")
            || lower.Contains("inkling2-mini")
            || lower.Contains("qwen3.8-flash-next")
            || lower.Contains("hy4-flash");
    }

    /// <summary>
    /// Chooses "strata" or "llama" deterministically based on file format, model family, user preference and installed runtimes.
    /// </summary>
    public static string ResolveLlmEngineForModel(
        string modelFileName,
        string backendMode,
        bool llamaInstalled,
        bool strataInstalled,
        bool strataSupported)
    {
        if (IsStrataOnlyFile(modelFileName))
            return "strata";

        string mode = (backendMode ?? "auto").Trim().ToLowerInvariant();
        bool compatible = IsStrataCompatibleModelFile(modelFileName);

        if (mode == "llama")
            return "llama";

        if (mode == "strata")
            return (compatible && strataSupported && (strataInstalled || !llamaInstalled)) ? "strata" : "llama";

        // Auto mode: use Strata for native Strata families (Inkling-2-Mini, Qwen3.8-Flash-Next, Hy4-Flash)
        // or when llama.cpp is absent for compatible MoE models (e.g. Qwen3.6-35B-A3B).
        if (ModelPrefersStrataByDefault(modelFileName) && strataSupported && (strataInstalled || !llamaInstalled))
            return "strata";

        if (compatible && !llamaInstalled && strataInstalled && strataSupported)
            return "strata";

        return "llama";
    }

    public static bool IsAuxiliaryLlmFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return true;
        string n = Path.GetFileName(fileName);
        bool isStrata = n.EndsWith(".strata", StringComparison.OrdinalIgnoreCase);

        // Hide auxiliary vision mmproj / Vision shards / PLE lookup tables / MTP & draft helpers / non-first split shards
        if (n.Contains("mmproj", StringComparison.OrdinalIgnoreCase)) return true;
        if (isStrata && (n.Contains("vision", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith("-mtp.strata", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith("_mtp.strata", StringComparison.OrdinalIgnoreCase))) return true;
        if (n.StartsWith("dspark-", StringComparison.OrdinalIgnoreCase)) return true;
        if (n.StartsWith("mtp-", StringComparison.OrdinalIgnoreCase)) return true;
        if (n.Contains("-ple-", StringComparison.OrdinalIgnoreCase)
            || n.Contains("_ple_", StringComparison.OrdinalIgnoreCase)) return true;
        var m = System.Text.RegularExpressions.Regex.Match(n, @"-(\d{5})-of-(\d{5})\.gguf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && m.Groups[1].Value != "00001") return true;
        return false;
    }

    public List<LlmModelOption> GetAvailableLlmModels()
    {
        string modelsDir = HubConfig.LlmModelsDir;
        if (!Directory.Exists(modelsDir)) return [];
        return Directory.EnumerateFiles(modelsDir)
            .Where(f =>
            {
                bool isGguf = f.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
                bool isStrata = f.EndsWith(".strata", StringComparison.OrdinalIgnoreCase);
                if (!isGguf && !isStrata) return false;
                return !IsAuxiliaryLlmFile(f);
            })
            .Select(f =>
            {
                string name = Path.GetFileName(f);
                return new LlmModelOption(name, FriendlyLlmName(name), f);
            })
            .OrderByDescending(m => m.FileName.EndsWith(".strata", StringComparison.OrdinalIgnoreCase)
                                 || m.FileName.Contains("HauhauCS", StringComparison.OrdinalIgnoreCase)
                                 || m.FileName.Contains("heretic", StringComparison.OrdinalIgnoreCase))
            .ThenBy(m => m.FileName)
            .ToList();
    }

    public static string FriendlyLlmName(string fileName)
    {
        string lower = fileName.ToLowerInvariant();
        if (lower.Contains("qwen4-35b-a3b"))
        {
            if (lower.EndsWith(".strata"))
            {
                if (lower.Contains("compact")) return "Qwen 4 35B-A3B — Compact [⚡ Strata]";
                if (lower.Contains("balanced")) return "Qwen 4 35B-A3B — Balanced [⚡ Strata]";
                if (lower.Contains("ultra")) return "Qwen 4 35B-A3B — Ultra [⚡ Strata]";
                return "Qwen 4 35B-A3B [⚡ Strata]";
            }
            if (lower.Contains("ud-iq2_xxs")) return "Qwen 4 35B-A3B — Unsloth UD-IQ2_XXS (MoE + Vision)";
            if (lower.Contains("ud-iq3_xxs")) return "Qwen 4 35B-A3B — Unsloth UD-IQ3_XXS (MoE + Vision)";
            if (lower.Contains("ud-iq4_xs")) return "Qwen 4 35B-A3B — Unsloth UD-IQ4_XS (MoE + Vision)";
            if (lower.Contains("ud-q4_k_xl")) return "Qwen 4 35B-A3B — Unsloth UD-Q4_K_XL (MoE + Vision)";
            return "Qwen 4 35B-A3B MoE (llama.cpp / ⚡ Strata)";
        }
        if (lower.Contains("inkling-2-mini"))
        {
            if (lower.Contains("sqv2-20") || lower.Contains("sq-20"))
                return "Inkling 2 Mini — SQ-20 [⚡ Strata]";
            if (lower.Contains("sq-15"))
                return "Inkling 2 Mini — SQ-15 [⚡ Strata]";
            if (lower.Contains("sq-10"))
                return "Inkling 2 Mini — SQ-10 [⚡ Strata]";
            if (lower.Contains("gsq-rco-iq3_s"))
                return "Inkling 2 Mini — GSQ-RCO IQ3_S [⚡ Strata]";
            if (lower.Contains("ud-q4_k_xl"))
                return "Inkling 2 Mini — Unsloth UD-Q4_K_XL [⚡ Strata]";
            return "Inkling 2 Mini [⚡ Strata]";
        }
        if (lower.Contains("qwen3.8-flash-next"))
        {
            if (lower.Contains("iq1_m") || lower.Contains("coder"))
                return "Qwen 3.8 Flash Next Coder — IQ1_M [⚡ Strata]";
            return "Qwen 3.8 Flash Next [⚡ Strata]";
        }
        if (lower.Contains("hy4-flash"))
            return "Tencent Hy4-Flash MoE [⚡ Strata]";
        if (lower.Contains("ornith-1.5-35b"))
            return "Ornith 1.5 35B-A3B MoE [Strata / llama.cpp]";
        if (lower.Contains("gemma-4-26b"))
            return "Gemma 4 26B-A4B MoE — Google (живой язык + русский)";
        if (lower.Contains("gemma-4-12b"))
            return "Gemma 4 12B — Google";
        if (lower.Contains("gpt-oss-20b"))
            return "GPT-OSS 20B MoE — OpenAI";
        if (lower.Contains("devstral"))
            return "Devstral Small 2 24B — Mistral (Кодинг)";
        if (lower.Contains("cydonia"))
            return "Cydonia 24B v4.3 — TheDrummer (Творчество, свободная)";
        if (lower.Contains("glm-4.7"))
            return "GLM-4.7-Flash 30B MoE — Z.AI";
        if (lower.Contains("nemotron-3"))
            return "Nemotron-3-Nano 30B MoE — NVIDIA";
        if (lower.Contains("deepseek-r1"))
            return "DeepSeek-R1-0528 8B — DeepSeek";
        if (lower.Contains("qwen3-next-80b") && lower.Contains("abliterated"))
            return "Qwen3-Next 80B-A3B MoE — Abliterated (свободная, 80B)";
        if (lower.Contains("qwen3-next-80b"))
            return "Qwen3-Next 80B-A3B MoE — Unsloth (80B)";
        if (lower.Contains("qwen3.8") && lower.Contains("hauhaucs"))
            return "Qwen 3.8 27B — HauhauCS Aggressive (свободная, Q3_K_P)";
        if (lower.Contains("qwen3.8") && lower.Contains("q6_k"))
            return "Qwen 3.8 27B — Unsloth (UD-Q6_K, 6-бит)";
        if (lower.Contains("qwen3.8"))
            return "Qwen 3.8 27B — Оригинал Unsloth";
        if (lower.Contains("hauhaucs") && lower.Contains("aggressive"))
            return "Qwen 3.6 35B MoE — HauhauCS Aggressive (свободная, Q4_K_M)";
        if (lower.Contains("heretic"))
            return "Qwen 3.6 — Heretic (свободная, Q4_K_M)";
        if (lower.Contains("qwen3.6-35b-a3b-ud-q4_k_m"))
            return "Qwen 3.6 — Оригинал Unsloth (Q4_K_M)";
        if (lower.Contains("qwen3-4b-instruct"))
            return "Qwen 3 4B Instruct — Помощник по Хабу (2.33 ГБ)";
        return Path.GetFileNameWithoutExtension(fileName);
    }

    public string GetActiveLlmFileName()
    {
        var available = GetAvailableLlmModels();
        if (File.Exists(ActiveLlmFile))
        {
            string saved = File.ReadAllText(ActiveLlmFile).Trim();
            if (available.Any(m => m.FileName.Equals(saved, StringComparison.OrdinalIgnoreCase)))
                return saved;
        }
        return available.FirstOrDefault()?.FileName ?? "Qwen3.6-35B-A3B-UD-Q4_K_M.gguf";
    }

    public void SetActiveLlmFileName(string fileName)
    {
        string safeName = Path.GetFileName((fileName ?? "").Trim());
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
            throw new ArgumentException("Некорректное имя файла модели.", nameof(fileName));
        Directory.CreateDirectory(HubConfig.LlmRoot);
        HubConfig.AtomicWriteText(ActiveLlmFile, safeName);
    }

    public string GetEffectiveDirectorLlmFileName()
    {
        string configured = HubConfig.Current.DirectorLlmFile?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var available = GetAvailableLlmModels();
            var match = available.FirstOrDefault(m => m.FileName.Equals(configured, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.FileName;
        }
        return GetActiveLlmFileName();
    }

    public async Task<string> EnsureDirectorLlmRunningAsync(Action<string>? onProgress = null)
    {
        string desired = GetEffectiveDirectorLlmFileName();
        string desiredPath = Path.Combine(HubConfig.LlmModelsDir, desired);
        bool hasAnyEngine = RuntimeInstaller.IsLlamaInstalled() || RuntimeInstaller.IsStrataInstalled();
        if (!hasAnyEngine || !File.Exists(desiredPath))
            throw new InvalidOperationException("Для Режиссёра нужна локальная LLM и движок llama.cpp или Strata. Установи их во вкладке «Модели и GPU».");

        // Fast path: if compact 4B assistant is selected and already running on :18082, reuse it directly
        if (desired.Equals(Path.GetFileName(HubAssistantService.AssistantModelPath), StringComparison.OrdinalIgnoreCase))
        {
            var asst = new HubAssistantService();
            if (await asst.IsAssistantServerRunningAsync())
                return $"{HubAssistantService.AssistantBaseUrl}/v1/chat/completions";
        }

        await WaitForLlmLifecycleLockAsync(onProgress, CancellationToken.None);
        try
        {
            var qwen = GetService("qwen");
            bool qwenRunning = await IsRunningAsync(qwen);
            if (qwenRunning)
            {
                string? loadedModel = _lastStartedQwenModel ?? await QueryLoadedQwenModelNameAsync();
                if (loadedModel is not null && loadedModel.Contains(Path.GetFileNameWithoutExtension(desired), StringComparison.OrdinalIgnoreCase))
                    return $"http://127.0.0.1:{HubConfig.Current.QwenPort}/v1/chat/completions";

                // Different LLM is currently loaded — switch cleanly to the selected Director model
                ReportLlmProgress(onProgress, $"Переключение LLM на модель Режиссёра ({FriendlyLlmName(desired)})...");
                await StopServiceAsync("qwen");
            }
            else
            {
                // Free ComfyUI / other GPU services before loading Director LLM
                foreach (var other in Services.Where(s => s.UsesGpu && s.Id != "qwen"))
                {
                    if (await IsRunningAsync(other))
                    {
                        ReportLlmProgress(onProgress, $"Освобождение GPU: остановка {other.Name}...");
                        await StopServiceAsync(other.Id);
                    }
                }
            }

            await StartQwenLockedAsync(onProgress, overrideModelFile: desired);
            return $"http://127.0.0.1:{HubConfig.Current.QwenPort}/v1/chat/completions";
        }
        finally
        {
            _currentLlmStartStatus = null;
            _llmLifecycleLock.Release();
        }
    }

    public bool HasVisionForModel(string? modelFile)
    {
        if (string.IsNullOrWhiteSpace(modelFile)) return false;
        if (FindMatchingMmprojForModel(modelFile) is not null) return true;
        try
        {
            if (IsStrataCompatibleModelFile(modelFile) && Directory.Exists(HubConfig.LlmModelsDir))
                return Directory.EnumerateFiles(HubConfig.LlmModelsDir, "*Vision*.strata").Any();
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Non-destructive speculative preload (e.g. immediately on Alt+Space open):
    /// loads the preferred LLM into VRAM/RAM while the user is speaking/typing,
    /// but never kills an active ComfyUI generation or switches away from another loaded LLM.
    /// </summary>
    public async Task<PreloadLlmResult> PreloadLlmModelAsync(
        string? preferredModelFile,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        string desired = !string.IsNullOrWhiteSpace(preferredModelFile)
            ? preferredModelFile.Trim()
            : GetActiveLlmFileName();

        var available = GetAvailableLlmModels();
        bool hasAnyEngine = RuntimeInstaller.IsLlamaInstalled() || RuntimeInstaller.IsStrataInstalled();
        if (available.Count == 0 || !hasAnyEngine)
            return new PreloadLlmResult(false, "", false, "no_model");

        var match = available.FirstOrDefault(m => m.FileName.Equals(desired, StringComparison.OrdinalIgnoreCase))
                    ?? available[0];
        desired = match.FileName;
        bool hasVision = HasVisionForModel(desired);

        await WaitForLlmLifecycleLockAsync(onProgress, ct);
        try
        {
            var qwen = GetService("qwen");
            if (await IsRunningAsync(qwen))
            {
                string? loadedModel = _lastStartedQwenModel ?? await QueryLoadedQwenModelNameAsync();
                if (loadedModel is not null && loadedModel.Contains(Path.GetFileNameWithoutExtension(desired), StringComparison.OrdinalIgnoreCase))
                    return new PreloadLlmResult(true, desired, hasVision, "already_running");

                // Another model is currently loaded — do not destructively unload it on speculative open
                return new PreloadLlmResult(false, desired, hasVision, "other_model_active");
            }

            // Do not kill an active ComfyUI / GPU service during speculative open
            foreach (var other in Services.Where(s => s.UsesGpu && s.Id != "qwen"))
            {
                if (await IsRunningAsync(other))
                    return new PreloadLlmResult(false, desired, hasVision, "gpu_busy_other");
            }

            await StartQwenLockedAsync(onProgress, overrideModelFile: desired);
            return new PreloadLlmResult(true, desired, hasVision, "loaded");
        }
        finally
        {
            _currentLlmStartStatus = null;
            _llmLifecycleLock.Release();
        }
    }

    public async Task<(string EndpointUrl, string ModelFile, bool HasVision)> EnsureLlmModelRunningAsync(
        string? preferredModelFile,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        string desired = !string.IsNullOrWhiteSpace(preferredModelFile)
            ? preferredModelFile.Trim()
            : GetActiveLlmFileName();

        var available = GetAvailableLlmModels();
        bool hasAnyEngine = RuntimeInstaller.IsLlamaInstalled() || RuntimeInstaller.IsStrataInstalled();
        if (available.Count == 0 || !hasAnyEngine)
            throw new InvalidOperationException("Нет установленной LLM или движка (llama.cpp / Strata). Установи модель во вкладке «Модели и GPU».");

        var match = available.FirstOrDefault(m => m.FileName.Equals(desired, StringComparison.OrdinalIgnoreCase))
                    ?? available[0];
        desired = match.FileName;
        bool hasVision = HasVisionForModel(desired);

        await WaitForLlmLifecycleLockAsync(onProgress, ct);
        try
        {
            var qwen = GetService("qwen");
            bool qwenRunning = await IsRunningAsync(qwen);
            if (qwenRunning)
            {
                string? loadedModel = _lastStartedQwenModel ?? await QueryLoadedQwenModelNameAsync();
                if (loadedModel is not null && loadedModel.Contains(Path.GetFileNameWithoutExtension(desired), StringComparison.OrdinalIgnoreCase))
                    return ($"http://127.0.0.1:{HubConfig.Current.QwenPort}/v1/chat/completions", desired, hasVision);

                ReportLlmProgress(onProgress, $"Переключение на модель ассистента ({FriendlyLlmName(desired)})...");
                await StopServiceAsync("qwen");
            }
            else
            {
                foreach (var other in Services.Where(s => s.UsesGpu && s.Id != "qwen"))
                {
                    if (await IsRunningAsync(other))
                    {
                        ReportLlmProgress(onProgress, $"Освобождение GPU: остановка {other.Name}...");
                        await StopServiceAsync(other.Id);
                    }
                }
            }

            await StartQwenLockedAsync(onProgress, overrideModelFile: desired);
            return ($"http://127.0.0.1:{HubConfig.Current.QwenPort}/v1/chat/completions", desired, hasVision);
        }
        finally
        {
            _currentLlmStartStatus = null;
            _llmLifecycleLock.Release();
        }
    }

    private async Task WaitForLlmLifecycleLockAsync(Action<string>? onProgress, CancellationToken ct)
    {
        if (_llmLifecycleLock.Wait(0))
            return;

        // Another caller (e.g. Alt+Space speculative preload) is already loading the LLM — mirror its live progress
        string? cur = _currentLlmStartStatus;
        onProgress?.Invoke(!string.IsNullOrWhiteSpace(cur) ? cur : "Модель загружается в память...");
        Action<string>? forwarder = onProgress is not null ? msg => onProgress(msg) : null;
        if (forwarder is not null)
            LlmStartupProgress += forwarder;
        try
        {
            await _llmLifecycleLock.WaitAsync(ct);
        }
        finally
        {
            if (forwarder is not null)
                LlmStartupProgress -= forwarder;
        }
    }

    private void ReportLlmProgress(Action<string>? onProgress, string msg)
    {
        _currentLlmStartStatus = msg;
        try { onProgress?.Invoke(msg); } catch { }
        try { LlmStartupProgress?.Invoke(msg); } catch { }
    }

    private static async Task<string?> QueryLoadedQwenModelNameAsync()
    {
        try
        {
            using var resp = await Http.GetAsync($"http://127.0.0.1:{HubConfig.Current.QwenPort}/v1/models");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
                return data[0].GetProperty("id").GetString();
        }
        catch { }
        return null;
    }

    private async Task StartQwenAsync(Action<string>? onProgress, string? overrideModelFile = null)
    {
        await WaitForLlmLifecycleLockAsync(onProgress, CancellationToken.None);
        try
        {
            await StartQwenLockedAsync(onProgress, overrideModelFile);
        }
        finally
        {
            _currentLlmStartStatus = null;
            _llmLifecycleLock.Release();
        }
    }

    private async Task StartQwenLockedAsync(Action<string>? onProgress, string? overrideModelFile = null)
    {
        Action<string> progress = msg => ReportLlmProgress(onProgress, msg);
        var svc = GetService("qwen");
        if (await IsRunningAsync(svc)) return;

        // Free compact assistant server if it was occupying VRAM before launching full LLM
        await HubAssistantService.StopAssistantServerAsync();

        string root = HubConfig.LlmRoot;
        string activeFile = Path.GetFileName(!string.IsNullOrWhiteSpace(overrideModelFile) ? overrideModelFile.Trim() : GetActiveLlmFileName());
        if (string.IsNullOrWhiteSpace(activeFile) || activeFile is "." or "..")
            throw new InvalidOperationException("Некорректное имя файла LLM-модели.");
        _lastStartedQwenModel = activeFile;

        string modelsDir = Path.GetFullPath(HubConfig.LlmModelsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string modelPath = Path.GetFullPath(Path.Combine(modelsDir, activeFile));
        if (!modelPath.StartsWith(modelsDir, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException($"Небезопасный путь модели: {activeFile}");
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Файл модели не найден: {modelPath}. Скачай модель во вкладке «Модели и GPU».");

        var cfg = HubConfig.Current;
        var gpuMetrics = await QueryGpuAsync();
        double vramGb = gpuMetrics is not null ? gpuMetrics.VramTotalMiB / 1024.0 : 0;
        var hwProfile = HardwareAdvisor.BuildProfile(gpuMetrics?.Name, vramGb, QueryRam().totalGB, 100);
        bool strataSupported = RuntimeInstaller.EvaluateStrataHardwareSupport(hwProfile).Supported;
        string chosenEngine = ResolveLlmEngineForModel(
            activeFile,
            cfg.LlmBackendMode,
            RuntimeInstaller.IsLlamaInstalled(),
            RuntimeInstaller.IsStrataInstalled(),
            strataSupported);

        if (chosenEngine == "strata")
        {
            await StartStrataServerAsync(svc, activeFile, modelPath, hwProfile, progress);
            return;
        }

        _lastStartedLlmEngine = "llama";
        progress($"Запуск llama-server ({FriendlyLlmName(activeFile)})...");
        string runtimeDir = HubConfig.LlmRuntimeDir;
        string exe = RuntimeInstaller.FindLlamaExePath();
        if (string.IsNullOrEmpty(exe))
            throw new FileNotFoundException($"Движок llama.cpp не установлен в {runtimeDir}. Нажми «Установить llama.cpp» на карточке сервиса или во вкладке «Система».");
        List<string> extraArgs;
        if (File.Exists(HubConfig.LlmServerArgsPath))
        {
            extraArgs = (JsonSerializer.Deserialize<string[]>(File.ReadAllText(HubConfig.LlmServerArgsPath)) ?? []).ToList();
        }
        else
        {
            extraArgs =
            [
                "--alias", Path.GetFileNameWithoutExtension(activeFile),
                "--host", "127.0.0.1",
                "--port", cfg.QwenPort.ToString(),
                "--ctx-size", "32768",
                "--parallel", "1",
                "--fit", "on",
                "--fit-target", "1024",
                "--flash-attn", "on",
                "--cache-type-k", "q8_0",
                "--cache-type-v", "q8_0",
                "--jinja",
                "--temp", cfg.LlmTemperature.ToString("0.0#", CultureInfo.InvariantCulture),
                "--top-p", cfg.LlmTopP.ToString("0.0#", CultureInfo.InvariantCulture),
                "--top-k", cfg.LlmTopK.ToString(),
                "--min-p", cfg.LlmMinP.ToString("0.0#", CultureInfo.InvariantCulture),
                "--presence-penalty", cfg.LlmPresencePenalty.ToString("0.0#", CultureInfo.InvariantCulture),
                "--repeat-penalty", cfg.LlmRepeatPenalty.ToString("0.0#", CultureInfo.InvariantCulture),
                "--repeat-last-n", "256",
                "--dry-multiplier", cfg.LlmDryMultiplier.ToString("0.0#", CultureInfo.InvariantCulture),
                "--dry-base", "1.75",
                "--dry-allowed-length", "2",
                "--dry-penalty-last-n", "512",
                "--metrics"
            ];
        }

        // Apply HubConfig tuning overrides or smart Dense 27B / compact laptop Vulkan auto-profile
        long modelBytes = 0;
        try { modelBytes = new FileInfo(modelPath).Length; } catch { }
        string exeDir = Path.GetDirectoryName(exe) ?? "";
        bool isWindowsVulkan = OperatingSystem.IsWindows()
            && File.Exists(Path.Combine(exeDir, "ggml-vulkan.dll"))
            && !File.Exists(Path.Combine(exeDir, "ggml-cuda.dll"));

        int targetCtx = cfg.LlmCtxSize > 0
            ? cfg.LlmCtxSize
            : (activeFile.Contains("qwen3.8", StringComparison.OrdinalIgnoreCase) ? 32768
                : (isWindowsVulkan && modelBytes > 0 && modelBytes <= 5_500_000_000L ? 16384 : 0));
        int targetFit = cfg.LlmFitTargetMiB > 0
            ? cfg.LlmFitTargetMiB
            : (activeFile.Contains("qwen3.8", StringComparison.OrdinalIgnoreCase) ? 512 : 0);

        static void UpsertArg(List<string> list, string flag, string value)
        {
            for (int i = 0; i < list.Count - 1; i++)
            {
                if (list[i] == flag)
                {
                    list[i + 1] = value;
                    return;
                }
            }
            list.Add(flag);
            list.Add(value);
        }

        UpsertArg(extraArgs, "--alias", Path.GetFileNameWithoutExtension(activeFile));
        UpsertArg(extraArgs, "--port", cfg.QwenPort.ToString());
        string? mmprojPath = FindMatchingMmprojForModel(activeFile);
        if (!string.IsNullOrWhiteSpace(mmprojPath))
            UpsertArg(extraArgs, "--mmproj", mmprojPath);
        if (targetCtx > 0) UpsertArg(extraArgs, "--ctx-size", targetCtx.ToString());
        if (targetFit > 0) UpsertArg(extraArgs, "--fit-target", targetFit.ToString());
        UpsertArg(extraArgs, "--temp", cfg.LlmTemperature.ToString("0.0#", CultureInfo.InvariantCulture));
        UpsertArg(extraArgs, "--top-p", cfg.LlmTopP.ToString("0.0#", CultureInfo.InvariantCulture));
        UpsertArg(extraArgs, "--top-k", cfg.LlmTopK.ToString());
        UpsertArg(extraArgs, "--min-p", cfg.LlmMinP.ToString("0.0#", CultureInfo.InvariantCulture));
        UpsertArg(extraArgs, "--presence-penalty", cfg.LlmPresencePenalty.ToString("0.0#", CultureInfo.InvariantCulture));
        UpsertArg(extraArgs, "--repeat-penalty", cfg.LlmRepeatPenalty.ToString("0.0#", CultureInfo.InvariantCulture));
        UpsertArg(extraArgs, "--repeat-last-n", "256");
        if (cfg.LlmDryMultiplier > 0.001)
        {
            UpsertArg(extraArgs, "--dry-multiplier", cfg.LlmDryMultiplier.ToString("0.0#", CultureInfo.InvariantCulture));
            UpsertArg(extraArgs, "--dry-base", "1.75");
            UpsertArg(extraArgs, "--dry-allowed-length", "2");
            UpsertArg(extraArgs, "--dry-penalty-last-n", "512");
        }

        // Prevent infinite Qwen thinking loops via reasoning budget + don't re-feed old <think> blocks into history
        if (cfg.LlmReasoningBudget >= 0)
        {
            UpsertArg(extraArgs, "--reasoning-budget", cfg.LlmReasoningBudget.ToString());
            if (cfg.LlmReasoningBudget > 0)
            {
                UpsertArg(extraArgs, "--reasoning-budget-message", "[Thinking budget reached. Providing final answer now.]");
            }
        }
        if (!extraArgs.Contains("--no-reasoning-preserve") && !extraArgs.Contains("--reasoning-preserve"))
        {
            extraArgs.Add("--no-reasoning-preserve");
        }
        ApplyModelSpecificLlamaArgs(activeFile, extraArgs);

        // Write llama-server WebUI default config so browser chat inherits anti-loop sampling defaults!
        try
        {
            string webUiCfgPath = Path.Combine(HubConfig.ConfigDir, "llama-webui-config.json");
            Directory.CreateDirectory(HubConfig.ConfigDir);
            var webUiCfg = new Dictionary<string, object>
            {
                ["temperature"] = cfg.LlmTemperature,
                ["top_p"] = cfg.LlmTopP,
                ["top_k"] = cfg.LlmTopK,
                ["min_p"] = cfg.LlmMinP,
                ["presence_penalty"] = cfg.LlmPresencePenalty,
                ["repeat_penalty"] = cfg.LlmRepeatPenalty,
                ["repeat_last_n"] = 256,
                ["dry_multiplier"] = cfg.LlmDryMultiplier,
                ["dry_base"] = 1.75,
                ["dry_allowed_length"] = 2,
                ["dry_penalty_last_n"] = 512
            };
            File.WriteAllText(webUiCfgPath, JsonSerializer.Serialize(webUiCfg, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            UpsertArg(extraArgs, "--webui-config-file", webUiCfgPath);
        }
        catch { }

        var allArgs = new List<string> { "-m", modelPath };
        if ((OperatingSystem.IsMacOS() || isWindowsVulkan) && !extraArgs.Contains("-ngl") && !extraArgs.Contains("--n-gpu-layers"))
        {
            allArgs.Add("-ngl");
            allArgs.Add("99");
        }
        allArgs.AddRange(extraArgs);

        string logsDir = HubConfig.LlmLogsDir;
        Directory.CreateDirectory(logsDir);
        Dictionary<string, string>? linuxEnv = BuildLinuxLlamaEnv(exe);
        SpawnDetachedWithLogs(
            exe,
            allArgs,
            Path.GetDirectoryName(exe)!,
            Path.Combine(logsDir, "server.out.log"),
            Path.Combine(logsDir, "server.err.log"),
            linuxEnv);

        await WaitForHealthAsync(svc, TimeSpan.FromMinutes(5), progress);
    }

    /// <summary>
    /// Appends model-specific llama-server flags without overriding explicit user args.
    /// For Qwen4-35B-A3B, enables --lazy-mode auto so the ~10.7 GB PLE/Engram n-gram lookup table stays paged on SSD.
    /// </summary>
    public static void ApplyModelSpecificLlamaArgs(string? activeFile, List<string> extraArgs)
    {
        if (string.IsNullOrWhiteSpace(activeFile)) return;
        if (activeFile.Contains("qwen4", StringComparison.OrdinalIgnoreCase)
            && !extraArgs.Contains("--lazy-mode"))
        {
            extraArgs.Add("--lazy-mode");
            extraArgs.Add("auto");
        }
    }

    public const string Qwen4StrataRepoId = "strata-engine/Qwen4-35B-A3B-Strata";

    /// <summary>
    /// Official pinned Hugging Face tokenizer files required beside Qwen4-35B-A3B .strata models
    /// when Strata launches via --model-path (own=True mode skips network tokenizer fetches).
    /// </summary>
    public static readonly (string FileName, long ExpectedBytes, string ExpectedSha256)[] Qwen4StrataTokenizerFiles =
    [
        ("tokenizer.json", 13_305_274, "acfb8b5f1aefe5b6705cb33f4bd82e0525efcd6c26658f26a15397696983262e"),
        ("tokenizer_config.json", 8_645, "316eca8075beddb07a7b31357de252d0a208b9e550d44ec723459e46c8dafda9"),
        ("chat_template.jinja", 11_897, "33d8fe1cbc49b3320af4afe54b00b9cb14dbf26745e2284fa601bbf46eb958e0"),
        ("generation_config.json", 201, "fd7aeda4b1c5c23c80381ab32a06bde66a1da9a0266a3ae75eff7395c83a09fc")
    ];

    public static bool HasCompleteQwen4StrataTokenizer(string modelPath)
    {
        string? modelDir = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(modelDir)) return false;
        string tokDir = Path.Combine(modelDir, "tokenizer");
        foreach (var (name, expectedBytes, _) in Qwen4StrataTokenizerFiles)
        {
            string p = Path.Combine(tokDir, name);
            if (!File.Exists(p) || new FileInfo(p).Length != expectedBytes)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Selects "--ple q4" or "--ple q8" for Qwen 4 .strata launches based on which PLE table GGUF
    /// is actually present beside the model, preventing Strata from requesting a missing Q8 table on 32+ GB RAM PCs.
    /// </summary>
    public static string? ResolveQwen4StrataPleArg(string modelPath)
    {
        string? modelDir = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir)) return null;

        bool hasQ4 = File.Exists(Path.Combine(modelDir, "Qwen4-35B-A3B-PLE-Q4.gguf"));
        bool hasQ8 = File.Exists(Path.Combine(modelDir, "Qwen4-35B-A3B-PLE-Q8_0.gguf"));

        if (hasQ4 && !hasQ8) return "q4";
        if (hasQ8 && !hasQ4) return "q8";
        return null;
    }

    public const string Qwen4LoopAdapterFile = "Qwen4-35B-A3B-Loop.safetensors";
    public const long Qwen4LoopAdapterExpectedBytes = 147_355_424;

    /// <summary>
    /// Maps Hub effort presets (off | low | medium | high | xhigh) to Strata's native CLI --effort
    /// and a safe reasoning_budget_tokens cap so Qwen 4 does not enter infinite "Hmm. Hmm." thinking loops.
    /// For Qwen4-35B-A3B-Compact.strata, empirical multi-turn coding benchmarks show native "low" effort
    /// with a 3072-token thinking budget eliminates overthinking timeouts while keeping full code quality.
    /// </summary>
    public static (string CliEffort, int ReasoningBudgetTokens) ResolveStrataEffortAndBudget(
        string? effortSetting,
        int configuredReasoningBudget,
        bool antiLoop,
        bool isCompactModel = false)
    {
        string mode = (effortSetting ?? "medium").Trim().ToLowerInvariant();
        return mode switch
        {
            "off" => ("off", 0),
            "low" => ("low", antiLoop ? 1536 : (configuredReasoningBudget > 0 ? configuredReasoningBudget : 0)),
            "medium" => (
                isCompactModel ? "low" : "high",
                configuredReasoningBudget > 0 ? Math.Min(configuredReasoningBudget, 3072) : 3072),
            "xhigh" => ("xhigh", configuredReasoningBudget > 0 ? configuredReasoningBudget : 0),
            _ => ("high", configuredReasoningBudget > 0 ? configuredReasoningBudget : (antiLoop ? 6144 : 0))
        };
    }

    /// <summary>
    /// Applies the selected Strata effort preset to HubConfigData.
    /// Selecting "medium" automatically applies the full empirically verified recommended preset:
    /// Anti-Loop ON (fp16 KV + single slot + recover + close-retry) and Loop 2x OFF (keeps fast MTP active).
    /// Returns true when the recommended preset auto-configured companion flags.
    /// </summary>
    public static bool ApplyStrataEffortPreset(HubConfigData cfg, string? effortSetting)
    {
        string mode = (effortSetting ?? "medium").Trim().ToLowerInvariant();
        cfg.StrataEffort = mode;
        if (mode == "medium")
        {
            cfg.StrataAntiLoop = true;
            cfg.StrataQwen4Loop = false;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Determines whether a Qwen 4 .strata launch should upgrade KV cache precision from int8 to fp16
    /// when running in single-slot workstation mode (parallel=1). On 16 GB cards with Compact (10.7 GB),
    /// single-slot 128K fp16 KV uses 2.56 GiB (~14.6 GB total VRAM), cutting latency ~30% and eliminating
    /// int8-induced thinking hesitation.
    /// </summary>
    public static bool ShouldPreferStrataFp16Kv(string? activeFile, int ctxSize, double detectedVramGb)
    {
        if (string.IsNullOrWhiteSpace(activeFile) || detectedVramGb <= 0) return false;
        string lower = activeFile.ToLowerInvariant();
        if (!lower.Contains("qwen4") || !lower.EndsWith(".strata")) return false;

        int effectiveCtx = ctxSize >= 8192 ? ctxSize : 131072;
        if (lower.Contains("compact"))
        {
            if (effectiveCtx <= 65536) return detectedVramGb >= 11.5;
            if (effectiveCtx <= 131072) return detectedVramGb >= 15.0;
            return detectedVramGb >= 22.0;
        }
        if (lower.Contains("balanced"))
            return effectiveCtx <= 131072 ? detectedVramGb >= 24.0 : detectedVramGb >= 32.0;
        if (lower.Contains("ultra"))
            return effectiveCtx <= 131072 && detectedVramGb >= 32.0;

        return false;
    }

    /// <summary>
    /// Computes empirically tuned offload parameters for Qwen 4 .strata tiers whose experts spill into host RAM
    /// over PCIe (e.g. Balanced 21.1 GB on 12-16 GB VRAM or Ultra 28 GB on &lt; 30 GB VRAM).
    /// On RTX 4080 16 GB, Balanced with MTP ON triggers WDDM paging, clamps prefill chunk 512-&gt;256, and multiplies
    /// PCIe expert transfers (~38-41 tok/s decode, ~210-355 tok/s prefill). Disabling MTP, setting --vram-reserve 1024,
    /// keeping --kv int8, and auto-selecting 64K context lifts Balanced to ~52-58 tok/s decode (+41%) and ~767-853 tok/s
    /// prefill (x2.4) while keeping ~52.4% of hot experts resident in VRAM with zero WDDM paging.
    /// Cards that fit 100% of experts in VRAM (Compact on 12-16 GB+, Balanced on 22+ GB, Ultra on 30+ GB) keep MTP ON.
    /// </summary>
    public static (bool DisableMtp, int VramReserveMiB, int EffectiveCtxSize) ResolveStrataOffloadTuning(
        string? activeFile,
        int configuredCtxSize,
        double detectedVramGb)
    {
        if (string.IsNullOrWhiteSpace(activeFile) || detectedVramGb <= 0)
            return (false, 0, configuredCtxSize);

        string lower = activeFile.ToLowerInvariant();
        if (!lower.Contains("qwen4") || !lower.EndsWith(".strata"))
            return (false, 0, configuredCtxSize);

        bool isOffloadedBalanced = lower.Contains("balanced") && detectedVramGb < 22.0;
        bool isOffloadedUltra = lower.Contains("ultra") && detectedVramGb < 30.0;
        if (!isOffloadedBalanced && !isOffloadedUltra)
            return (false, 0, configuredCtxSize);

        int effectiveCtx = configuredCtxSize >= 8192 ? configuredCtxSize : 65536;
        return (DisableMtp: true, VramReserveMiB: 1024, EffectiveCtxSize: effectiveCtx);
    }

    public static string GetStrataRunDefaultsPath()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Strata", "run-defaults.json");
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "strata", "run-defaults.json");
    }

    /// <summary>
    /// Writes Strata's official user-wide run-defaults.json so every strata launch inherits
    /// the configured thinking budget and anti-loop coding sampling defaults.
    /// </summary>
    public static void WriteStrataRunDefaults(
        int reasoningBudgetTokens,
        bool antiLoop,
        double temperature = 0.7,
        string? overridePath = null)
    {
        string path = string.IsNullOrWhiteSpace(overridePath) ? GetStrataRunDefaultsPath() : overridePath;
        try
        {
            System.Text.Json.Nodes.JsonObject root;
            if (File.Exists(path))
            {
                root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject
                    ?? new System.Text.Json.Nodes.JsonObject();
            }
            else
            {
                root = new System.Text.Json.Nodes.JsonObject();
            }

            if (reasoningBudgetTokens > 0)
                root["reasoning_budget_tokens"] = reasoningBudgetTokens;
            else
                root.Remove("reasoning_budget_tokens");

            if (antiLoop)
            {
                var sampling = root["sampling"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
                bool isNonThinking = reasoningBudgetTokens == 0 && temperature <= 0.75;
                sampling["temperature"] = isNonThinking ? 0.7 : 1.0;
                sampling["top_p"] = isNonThinking ? 0.8 : 0.95;
                sampling["top_k"] = 20;
                root["sampling"] = sampling;
            }
            else
            {
                root.Remove("sampling");
            }

            HubConfig.AtomicWriteText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static string GetStrataLaunchDir() =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "strata", "launch");

    /// <summary>
    /// Finds an already-prepared Strata launch config JSON matching the requested model file
    /// (with a valid tokenizer/vocab.json) so we can launch serve.server directly with full
    /// server-side anti-loop recovery and repetition/presence penalties.
    /// </summary>
    public static string? FindPreparedStrataLaunchConfig(
        string modelPath,
        bool wantQwen4Loop,
        string? launchDirOverride = null)
    {
        string launchDir = string.IsNullOrWhiteSpace(launchDirOverride) ? GetStrataLaunchDir() : launchDirOverride;
        if (!Directory.Exists(launchDir) || string.IsNullOrWhiteSpace(modelPath)) return null;

        string targetFile = Path.GetFileName(modelPath);
        string? best = null;
        DateTime bestWrite = DateTime.MinValue;

        try
        {
            foreach (string jsonPath in Directory.EnumerateFiles(launchDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                if (jsonPath.EndsWith(".choices.json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string text = File.ReadAllText(jsonPath);
                    if (!text.Contains(targetFile, StringComparison.OrdinalIgnoreCase)) continue;

                    using var doc = JsonDocument.Parse(text);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("exe", out _)) continue;
                    if (!root.TryGetProperty("args", out var argsEl) || argsEl.ValueKind != JsonValueKind.Array) continue;

                    bool modelMatched = false;
                    bool hasLoopAdapter = false;
                    var argList = argsEl.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "").ToList();
                    for (int i = 0; i < argList.Count; i++)
                    {
                        if ((argList[i] == "--model" || argList[i] == "--native") && i + 1 < argList.Count
                            && Path.GetFileName(argList[i + 1]).Equals(targetFile, StringComparison.OrdinalIgnoreCase))
                        {
                            modelMatched = true;
                        }
                        if (argList[i] == "--loop-adapter")
                            hasLoopAdapter = true;
                    }
                    if (!modelMatched || hasLoopAdapter != wantQwen4Loop) continue;

                    string tokDir = root.TryGetProperty("tokenizer", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(tokDir) || !File.Exists(Path.Combine(tokDir, "vocab.json")))
                        continue;

                    DateTime wt = File.GetLastWriteTimeUtc(jsonPath);
                    if (wt > bestWrite)
                    {
                        bestWrite = wt;
                        best = jsonPath;
                    }
                }
                catch { }
            }
        }
        catch { }

        return best;
    }

    /// <summary>
    /// Creates a patched copy of a Strata launch config JSON with server-side anti-loop recovery
    /// ("reasoning_loop_recovery": "recover", "reasoning_close_retry": true), single-slot KV reuse
    /// ("parallel": 1), optional fp16 KV precision upgrade, official Qwen 4 sampling, thinking budget,
    /// effort level (both effort and reasoning_effort), port and optional context override.
    /// </summary>
    public static string BuildPatchedStrataLaunchConfig(
        string sourceJsonText,
        int port,
        int ctxSize,
        string cliEffort,
        int reasoningBudgetTokens,
        bool antiLoop,
        double temperature = 0.65,
        bool preferSingleSlot = true,
        bool preferFp16Kv = false,
        bool disableMtp = false,
        int vramReserveMiB = 0)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(sourceJsonText) as System.Text.Json.Nodes.JsonObject
            ?? throw new InvalidOperationException("Некорректный JSON-конфиг запуска Strata.");

        root["host"] = "127.0.0.1";
        root["port"] = port;
        root["open_browser"] = false;

        if (preferSingleSlot)
            root["parallel"] = 1;

        if (disableMtp)
        {
            root["drafting"] = "off";
            root["qwen4_mtp_mode"] = "off";
            root.Remove("qwen4_mtp");
        }

        if (!string.IsNullOrWhiteSpace(cliEffort))
        {
            string eff = cliEffort.Trim().ToLowerInvariant();
            string sw = eff == "off" ? "off" : "on";
            root["effort"] = eff;
            root["reasoning_effort"] = eff;
            root["thinking"] = sw;
            root["ui_thinking_written"] = sw;
        }

        if (ctxSize >= 8192 || preferFp16Kv || disableMtp || vramReserveMiB > 0)
        {
            foreach (string arrKey in new[] { "args", "args_written", "args_derived" })
            {
                if (root[arrKey] is not System.Text.Json.Nodes.JsonArray arr) continue;

                if (disableMtp)
                {
                    for (int i = arr.Count - 1; i >= 0; i--)
                    {
                        string? tok = arr[i]?.GetValue<string>();
                        if (tok is "--mtp" or "--spec")
                        {
                            if (i + 1 < arr.Count && !(arr[i + 1]?.GetValue<string>()?.StartsWith("--") ?? false))
                                arr.RemoveAt(i + 1);
                            arr.RemoveAt(i);
                        }
                    }
                }

                bool kvUpdated = false;
                bool ctxUpdated = false;
                bool vramReserveUpdated = false;
                for (int i = 0; i < arr.Count - 1; i++)
                {
                    string? tok = arr[i]?.GetValue<string>();
                    if (ctxSize >= 8192 && tok is "--max-ctx" or "--max-context")
                    {
                        arr[i + 1] = ctxSize.ToString(CultureInfo.InvariantCulture);
                        ctxUpdated = true;
                    }
                    else if (preferFp16Kv && tok == "--kv")
                    {
                        arr[i + 1] = "fp16";
                        kvUpdated = true;
                    }
                    else if (vramReserveMiB > 0 && tok == "--vram-reserve")
                    {
                        arr[i + 1] = vramReserveMiB.ToString(CultureInfo.InvariantCulture);
                        vramReserveUpdated = true;
                    }
                }
                if (ctxSize >= 8192 && !ctxUpdated)
                {
                    arr.Add("--max-ctx");
                    arr.Add(ctxSize.ToString(CultureInfo.InvariantCulture));
                }
                if (preferFp16Kv && !kvUpdated)
                {
                    arr.Add("--kv");
                    arr.Add("fp16");
                }
                if (vramReserveMiB > 0 && !vramReserveUpdated)
                {
                    arr.Add("--vram-reserve");
                    arr.Add(vramReserveMiB.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        if (reasoningBudgetTokens > 0)
            root["reasoning_budget_tokens"] = reasoningBudgetTokens;
        else
            root.Remove("reasoning_budget_tokens");

        if (antiLoop)
        {
            // Never apply repetition_penalty > 1.0 or heavy presence_penalty in Qwen 4 Thinking mode
            // (it causes synonym-soup degeneration). Use Strata's native phrase-level loop recovery
            // ("reasoning_loop_recovery": "recover") + reasoning_close_retry + official Qwen 4 sampling.
            root["reasoning_loop_recovery"] = "recover";
            root["reasoning_close_retry"] = true;
            bool nonThinking = string.Equals(cliEffort, "off", StringComparison.OrdinalIgnoreCase);
            System.Text.Json.Nodes.JsonObject samplingObj;
            if (nonThinking)
            {
                samplingObj = new System.Text.Json.Nodes.JsonObject
                {
                    ["temperature"] = 0.7,
                    ["top_p"] = 0.8,
                    ["top_k"] = 20,
                    ["presence_penalty"] = 1.5
                };
            }
            else
            {
                samplingObj = new System.Text.Json.Nodes.JsonObject
                {
                    ["temperature"] = 1.0,
                    ["top_p"] = 0.95,
                    ["top_k"] = 20
                };
            }
            root["sampling"] = samplingObj;

            var ud = new System.Text.Json.Nodes.JsonObject();
            foreach (var kv in samplingObj)
                ud[$"sampling.{kv.Key}"] = kv.Value?.DeepClone();
            if (reasoningBudgetTokens > 0)
                ud["reasoning_budget_tokens"] = reasoningBudgetTokens;
            root["user_defaults"] = ud;
        }
        else
        {
            root.Remove("reasoning_loop_recovery");
            root.Remove("reasoning_close_retry");
            root.Remove("sampling");
        }

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static async Task EnsureQwen4LoopAdapterAsync(
        string modelPath,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        string? modelDir = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(modelDir)) return;
        string dest = Path.Combine(modelDir, Qwen4LoopAdapterFile);
        if (File.Exists(dest) && new FileInfo(dest).Length >= Qwen4LoopAdapterExpectedBytes - 1024)
            return;

        onProgress?.Invoke("Докачка адаптера Qwen 4 Loop 2x (147 МБ, разово)...");
        var hf = new HuggingFaceClient();
        await hf.DownloadSingleFileAsync(
            "Qwen 4 Loop 2x",
            Qwen4StrataRepoId,
            Qwen4LoopAdapterFile,
            dest,
            1,
            1,
            onProgress: null,
            ct: ct);
    }

    public static async Task EnsureQwen4StrataTokenizerAsync(
        string modelPath,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (HasCompleteQwen4StrataTokenizer(modelPath)) return;

        string? modelDir = Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(modelDir)) return;
        string tokDir = Path.Combine(modelDir, "tokenizer");
        Directory.CreateDirectory(tokDir);

        onProgress?.Invoke("Докачка токенизатора Qwen 4 для Strata (~13.3 МБ, разово)...");
        var hf = new HuggingFaceClient();
        for (int i = 0; i < Qwen4StrataTokenizerFiles.Length; i++)
        {
            var (name, expectedBytes, _) = Qwen4StrataTokenizerFiles[i];
            string dest = Path.Combine(tokDir, name);
            if (File.Exists(dest) && new FileInfo(dest).Length == expectedBytes)
                continue;

            await hf.DownloadSingleFileAsync(
                "Qwen 4 Tokenizer",
                Qwen4StrataRepoId,
                $"tokenizer/{name}",
                dest,
                i + 1,
                Qwen4StrataTokenizerFiles.Length,
                onProgress: null,
                ct: ct);
        }
    }

    /// <summary>
    /// Removes stale Strata launch configs and pack directories created by pre-0.1.75 strata-control builds
    /// that misclassified Qwen 4 .strata files as Inkling-2-Mini (inkling2_loop), as well as incomplete
    /// Qwen 4 launch configs pointing to a tokenizer directory missing vocab.json.
    /// </summary>
    public static int CleanupMisclassifiedQwen4StrataCache(
        string? launchDirOverride = null,
        string? packsDirOverride = null)
    {
        int removed = 0;

        string launchDir = launchDirOverride ?? (OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "strata", "launch"));

        if (Directory.Exists(launchDir))
        {
            try
            {
                foreach (string jsonPath in Directory.EnumerateFiles(launchDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        string text = File.ReadAllText(jsonPath);
                        if (!text.Contains("qwen4", StringComparison.OrdinalIgnoreCase))
                            continue;

                        bool shouldRemove = false;
                        using (var doc = JsonDocument.Parse(text))
                        {
                            var root = doc.RootElement;
                            string arch = root.TryGetProperty("arch", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
                            string baseFam = root.TryGetProperty("base_family", out var bf) && bf.ValueKind == JsonValueKind.String ? bf.GetString() ?? "" : "";
                            string customSrc = root.TryGetProperty("custom_source", out var cs) && cs.ValueKind == JsonValueKind.String ? cs.GetString() ?? "" : "";
                            string tokDir = root.TryGetProperty("tokenizer", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() ?? "" : "";

                            bool mentionsQwen4 = customSrc.Contains("qwen4", StringComparison.OrdinalIgnoreCase)
                                || text.Contains("qwen4", StringComparison.OrdinalIgnoreCase);
                            bool pointsToInkling = arch.Equals("inkling2_loop", StringComparison.OrdinalIgnoreCase)
                                || baseFam.Equals("inkling-2-mini", StringComparison.OrdinalIgnoreCase)
                                || text.Contains("strata-inkling", StringComparison.OrdinalIgnoreCase);
                            bool missingTokenizerVocab = mentionsQwen4
                                && !string.IsNullOrWhiteSpace(tokDir)
                                && !File.Exists(Path.Combine(tokDir, "vocab.json"));

                            shouldRemove = (mentionsQwen4 && pointsToInkling) || missingTokenizerVocab;
                        }

                        if (!shouldRemove) continue;

                        File.Delete(jsonPath);
                        removed++;

                        string stem = Path.GetFileNameWithoutExtension(jsonPath);
                        string logPath = Path.Combine(launchDir, $"{stem}.engine.log");
                        if (File.Exists(logPath))
                        {
                            try { File.Delete(logPath); } catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        string packsDir = packsDirOverride ?? Path.Combine(HubConfig.StrataDataDir, "packs");
        if (Directory.Exists(packsDir))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(packsDir))
                {
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith("inkling-2-mini-custom-qwen4", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            Directory.Delete(dir, recursive: true);
                            removed++;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        return removed;
    }

    private async Task StartStrataServerAsync(
        ServiceDefinition svc,
        string activeFile,
        string modelPath,
        HardwareProfile hwProfile,
        Action<string>? onProgress)
    {
        var support = RuntimeInstaller.EvaluateStrataHardwareSupport(hwProfile);
        if (!support.Supported)
            throw new InvalidOperationException(support.ReasonRu);

        var (exe, script) = RuntimeInstaller.FindStrataEntrypoint();
        if (string.IsNullOrEmpty(exe))
            throw new FileNotFoundException($"Движок Strata Engine не установлен в {HubConfig.StrataRuntimeDir}. Установи Strata (~68 МБ) во вкладке «Система → Локальные движки».");

        if (activeFile.Contains("qwen4", StringComparison.OrdinalIgnoreCase))
        {
            if (!RuntimeInstaller.SupportsStrataQwen4())
            {
                string installedVer = RuntimeInstaller.GetInstalledStrataVersion() ?? "неизвестна";
                throw new InvalidOperationException(
                    $"Установленная версия Strata Engine (strata-control {installedVer}) не поддерживает архитектуру Qwen 4 " +
                    $"(требуется strata-control ≥ {RuntimeInstaller.MinStrataControlVersionForQwen4} / Strata v0.2.26+).\n\n" +
                    $"Открой «Система → Конфигурация → ⚡ Strata Engine → Обновить Strata» (1 клик, ~68 МБ), затем запусти модель снова.");
            }

            if (IsStrataOnlyFile(activeFile))
                await EnsureQwen4StrataTokenizerAsync(modelPath, onProgress);

            int cleaned = CleanupMisclassifiedQwen4StrataCache();
            if (cleaned > 0)
                onProgress?.Invoke($"Очищен устаревший кэш Strata ({cleaned}) перед запуском Qwen 4...");
        }

        _lastStartedLlmEngine = "strata";
        Directory.CreateDirectory(HubConfig.StrataDataDir);
        string logsDir = HubConfig.LlmLogsDir;
        Directory.CreateDirectory(logsDir);
        string outLogPath = Path.Combine(logsDir, "strata.out.log");
        string errLogPath = Path.Combine(logsDir, "strata.err.log");

        var cfg = HubConfig.Current;
        double detectedVramGb = hwProfile?.DetectedVramGB ?? 0;
        bool isQwen4Strata = activeFile.Contains("qwen4", StringComparison.OrdinalIgnoreCase) && IsStrataOnlyFile(activeFile);
        var (cliEffort, budgetTokens) = ResolveStrataEffortAndBudget(
            cfg.StrataEffort,
            cfg.LlmReasoningBudget,
            cfg.StrataAntiLoop,
            isCompactModel: isQwen4Strata);
        var (disableMtp, vramReserveMiB, effectiveCtxSize) = ResolveStrataOffloadTuning(
            activeFile,
            cfg.LlmCtxSize,
            detectedVramGb);

        // Fast & full-control path: when Strata already prepared a launch config for this model and Anti-Loop is enabled,
        // launch serve.server directly with a patched config so server-side reasoning_loop_recovery="recover",
        // reasoning_close_retry=true, single-slot KV reuse (parallel=1), fp16 KV (when VRAM fits) or PCIe-offload
        // optimization (no-MTP + vram-reserve 1024 + int8 KV for Balanced/Ultra on <22-30 GB VRAM) work for EVERY client.
        if (cfg.StrataAntiLoop && !string.IsNullOrEmpty(script))
        {
            string? preparedCfg = FindPreparedStrataLaunchConfig(modelPath, wantQwen4Loop: isQwen4Strata && cfg.StrataQwen4Loop);
            if (!string.IsNullOrWhiteSpace(preparedCfg))
            {
                bool useFp16Kv = ShouldPreferStrataFp16Kv(activeFile, effectiveCtxSize, detectedVramGb);
                string patchedJson = BuildPatchedStrataLaunchConfig(
                    File.ReadAllText(preparedCfg),
                    cfg.QwenPort,
                    effectiveCtxSize,
                    isQwen4Strata ? cliEffort : "",
                    budgetTokens,
                    antiLoop: true,
                    temperature: cfg.LlmTemperature,
                    preferSingleSlot: true,
                    preferFp16Kv: useFp16Kv,
                    disableMtp: disableMtp,
                    vramReserveMiB: vramReserveMiB);

                string activeCfgPath = Path.Combine(HubConfig.ConfigDir, "strata-active-launch.json");
                HubConfig.AtomicWriteText(activeCfgPath, patchedJson);

                string strataRootDir = Path.GetDirectoryName(script)!;
                var serveEnv = new Dictionary<string, string>
                {
                    ["PYTHONUTF8"] = "1",
                    ["PYTHONNOUSERSITE"] = "1",
                    ["PYTHONHOME"] = "",
                    ["PYTHONPATH"] = strataRootDir,
                    ["STRATA_DATA_DIR"] = HubConfig.StrataDataDir
                };

                string kvTag = useFp16Kv
                    ? "fp16 KV · 1 слот"
                    : (disableMtp
                        ? $"int8 KV · no-MTP · r{vramReserveMiB} · {(effectiveCtxSize > 0 ? $"{effectiveCtxSize / 1024}K" : "auto")}"
                        : "1 слот");
                onProgress?.Invoke($"Запуск ⚡ Strata ({FriendlyLlmName(activeFile)} · {kvTag} · effort={cliEffort} · recover)…");
                SpawnDetachedWithLogs(
                    exe,
                    ["-m", "serve.server", "--engine", "strata", "--config", activeCfgPath, "--host", "127.0.0.1", "--port", cfg.QwenPort.ToString(), "--no-api-key"],
                    strataRootDir,
                    outLogPath,
                    errLogPath,
                    serveEnv);

                await WaitForHealthAsync(svc, TimeSpan.FromMinutes(3), onProgress);
                return;
            }
        }

        var args = new List<string>();
        if (!string.IsNullOrEmpty(script)) args.Add(script);
        args.Add("launch");
        args.Add("--model-path");
        args.Add(modelPath);
        args.Add("--data-dir");
        args.Add(HubConfig.StrataDataDir);
        args.Add("--access");
        args.Add("local");
        args.Add("--port");
        args.Add(cfg.QwenPort.ToString());
        args.Add("--no-api-key");
        args.Add("--restart");
        args.Add("--yes");
        args.Add("--no-tui");
        if (isQwen4Strata)
        {
            string? pleArg = ResolveQwen4StrataPleArg(modelPath);
            if (!string.IsNullOrEmpty(pleArg))
            {
                args.Add("--ple");
                args.Add(pleArg);
            }

            args.Add("--effort");
            args.Add(cliEffort);

            WriteStrataRunDefaults(budgetTokens, cfg.StrataAntiLoop, cfg.LlmTemperature);

            if (cfg.StrataQwen4Loop)
            {
                await EnsureQwen4LoopAdapterAsync(modelPath, onProgress);
                args.Add("--loop");
                args.Add("on");
            }
            else
            {
                args.Add("--loop");
                args.Add("off");
            }
        }
        else if (cfg.StrataAntiLoop)
        {
            WriteStrataRunDefaults(
                cfg.LlmReasoningBudget > 0 ? cfg.LlmReasoningBudget : 0,
                antiLoop: true,
                temperature: cfg.LlmTemperature);
        }
        if (effectiveCtxSize > 0)
        {
            args.Add("--context");
            args.Add(effectiveCtxSize.ToString());
        }

        onProgress?.Invoke($"Запуск ⚡ Strata Engine ({FriendlyLlmName(activeFile)}) — при первом запуске может скачать ядро GPU...");

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(string.IsNullOrEmpty(script) ? exe : script)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        ApplyStrataEnv(psi);

        var outBuf = new StringBuilder();
        var errBuf = new StringBuilder();

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить процесс Strata.");
        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (outBuf) { outBuf.AppendLine(e.Data); }
            string line = e.Data.Trim();
            if (line.Length > 0 && line.Length <= 140)
                onProgress?.Invoke($"Strata: {line}");
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (errBuf) { errBuf.AppendLine(e.Data); }
        };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        // Strata launch --no-tui downloads the hardware engine on first run (may take several minutes), starts the server, and exits 0.
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Strata Engine не успел запуститься за 15 минут. Проверьте вкладку «Логи → strata.out.log».");
        }

        try
        {
            File.WriteAllText(outLogPath, outBuf.ToString(), Encoding.UTF8);
            File.WriteAllText(errLogPath, errBuf.ToString(), Encoding.UTF8);
        }
        catch { }

        if (proc.ExitCode != 0)
        {
            string errSnippet = errBuf.ToString().Trim();
            if (string.IsNullOrWhiteSpace(errSnippet)) errSnippet = outBuf.ToString().Trim();
            if (errSnippet.Length > 500) errSnippet = errSnippet[^500..];
            throw new InvalidOperationException($"Strata Engine завершился с кодом {proc.ExitCode}:\n{errSnippet}");
        }

        await WaitForHealthAsync(svc, TimeSpan.FromMinutes(3), onProgress);
    }

    public static Dictionary<string, string>? BuildLinuxLlamaEnv(string exePath)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        string? exeDir = Path.GetDirectoryName(exePath);
        if (!string.IsNullOrWhiteSpace(exeDir)) dirs.Add(exeDir);
        string rtDir = HubConfig.LlmRuntimeDir;
        if (Directory.Exists(rtDir))
        {
            dirs.Add(rtDir);
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(rtDir, "*", SearchOption.AllDirectories))
                    dirs.Add(sub);
            }
            catch { }
        }
        string? existing = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        if (!string.IsNullOrWhiteSpace(existing))
            dirs.Add(existing);
        return new Dictionary<string, string> { ["LD_LIBRARY_PATH"] = string.Join(':', dirs) };
    }

    private async Task StartClaudeAsync(Action<string>? onProgress)
    {
        await StartQwenAsync(onProgress);

        var claudeSvc = GetService("claude");
        if (!await IsRunningAsync(claudeSvc))
        {
            onProgress?.Invoke($"Запуск локального адаптера Claude (порт {HubConfig.Current.ClaudeBridgePort})...");
            string root = HubConfig.LlmRoot;
            string logsDir = HubConfig.LlmLogsDir;
            Directory.CreateDirectory(logsDir);
            SpawnDetachedWithLogs(
                OperatingSystem.IsWindows() ? "node.exe" : "node",
                [HubConfig.ClaudeBridgePath],
                root,
                Path.Combine(logsDir, "claude-bridge.out.log"),
                Path.Combine(logsDir, "claude-bridge.err.log"));

            await WaitForHealthAsync(claudeSvc, TimeSpan.FromSeconds(20), onProgress);
        }

        onProgress?.Invoke("Открытие Claude Desktop...");
        if (OperatingSystem.IsMacOS())
        {
            string macClaude = "/Applications/Claude.app/Contents/MacOS/Claude";
            if (!File.Exists(macClaude))
                throw new FileNotFoundException("Claude Desktop не найден в /Applications/Claude.app.");
            var macPsi = new ProcessStartInfo { FileName = macClaude, UseShellExecute = false };
            macPsi.Environment["CLAUDE_CONFIG_DIR"] = HubConfig.ClaudeConfigDir;
            Process.Start(macPsi);
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("Официального приложения Claude Desktop под Linux нет — используй встроенный Чат 2.0 или подключи MCP-сервер (Система → MCP JSON) к Claude Code CLI / Cursor / Antigravity.");
        }

        string? claudeInstall = await FindClaudeDesktopPathAsync();
        if (string.IsNullOrWhiteSpace(claudeInstall))
        {
            throw new FileNotFoundException("Пакет Claude Desktop (MSIX) не найден.");
        }

        string claudeExe = Path.Combine(claudeInstall, "app", "Claude.exe");
        var psi = new ProcessStartInfo
        {
            FileName = claudeExe,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(claudeExe)!
        };
        psi.Environment["CLAUDE_CONFIG_DIR"] = HubConfig.ClaudeConfigDir;
        Process.Start(psi);
    }

    private async Task StartComfyAsync(Action<string>? onProgress)
    {
        var svc = GetService("comfyui");
        if (await IsRunningAsync(svc)) return;

        // Free compact assistant server if it was occupying VRAM before launching ComfyUI
        await HubAssistantService.StopAssistantServerAsync();

        onProgress?.Invoke($"Запуск ComfyUI (порт {HubConfig.Current.ComfyPort})...");
        string comfyDir = HubConfig.ComfyRootDir;
        string pythonExe = HubConfig.VenvPythonPath;
        string mainPy = Path.Combine(comfyDir, "main.py");
        if (!File.Exists(mainPy) || !File.Exists(pythonExe))
            throw new FileNotFoundException($"Движок ComfyUI Portable не установлен ({comfyDir}). Нажми «Установить ComfyUI» на карточке сервиса или во вкладке «Настройки и MCP».");

        string logsDir = HubConfig.MediaLogsDir;
        Directory.CreateDirectory(logsDir);

        SpawnDetachedWithLogs(
            pythonExe,
            [mainPy, "--listen", "127.0.0.1", "--port", HubConfig.Current.ComfyPort.ToString(), "--disable-auto-launch", "--offline"],
            comfyDir,
            Path.Combine(logsDir, "comfy.out.log"),
            Path.Combine(logsDir, "comfy.err.log"));

        await WaitForHealthAsync(svc, TimeSpan.FromMinutes(3), onProgress);
    }

    private async Task WaitForHealthAsync(ServiceDefinition svc, TimeSpan timeout, Action<string>? onProgress)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await IsRunningAsync(svc))
            {
                onProgress?.Invoke($"{svc.Name} готов ({svc.Url})");
                return;
            }
            await Task.Delay(1500);
        }
        throw new TimeoutException($"{svc.Name} не ответил за {timeout.TotalSeconds:0} с. Проверьте вкладку «Логи».");
    }

    private static void SpawnDetachedWithLogs(
        string exe,
        IEnumerable<string> args,
        string workingDir,
        string outLog,
        string errLog,
        Dictionary<string, string>? env = null)
    {
        if (OperatingSystem.IsWindows())
        {
            // Direct ProcessStartInfo.ArgumentList launch (no cmd.exe /c shell parsing, no newline truncation, no shell injection)
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            if (env is not null)
            {
                foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            }

            var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить {Path.GetFileName(exe)}");
            ProcessJobGuard.TryAssign(proc);

            static void PumpStreamToLogFile(StreamReader reader, string logPath)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string? dir = Path.GetDirectoryName(logPath);
                        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                        await using var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, useAsync: true);
                        await using var writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                        string? line;
                        while ((line = await reader.ReadLineAsync()) is not null)
                        {
                            await writer.WriteLineAsync(line);
                        }
                    }
                    catch { }
                });
            }

            PumpStreamToLogFile(proc.StandardOutput, outLog);
            PumpStreamToLogFile(proc.StandardError, errLog);
            return;
        }
        else
        {
            static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";
            string argLine = string.Join(" ", args.Select(ShQuote));
            string shCmd = $"nohup {ShQuote(exe)} {argLine} > {ShQuote(outLog)} 2> {ShQuote(errLog)} < /dev/null &";

            var psi = new ProcessStartInfo
            {
                FileName = "/bin/sh",
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(shCmd);

            if (env is not null)
            {
                foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            }
            Process.Start(psi);
        }
    }

    private static async Task<string?> FindClaudeDesktopPathAsync()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command \"(Get-AppxPackage 'Claude' | Select-Object -First 1).InstallLocation\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc is null) return null;
        string output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
    }

    public string ReadLogsTail(string serviceId, int maxLines = 120)
    {
        var svc = GetService(serviceId);
        var sb = new StringBuilder();
        foreach (var file in svc.LogFiles)
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long start = Math.Max(0, fs.Length - 64 * 1024);
                fs.Seek(start, SeekOrigin.Begin);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                string content = sr.ReadToEnd();
                var lines = content.Split(["\r\n", "\n"], StringSplitOptions.None);
                var tail = string.Join(Environment.NewLine, lines.TakeLast(maxLines)).Trim();
                if (!string.IsNullOrEmpty(tail))
                {
                    sb.AppendLine($"=== {file} ===");
                    sb.AppendLine(tail);
                    sb.AppendLine();
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"=== {file} (ошибка чтения: {ex.Message}) ===");
            }
        }
        return sb.Length > 0 ? sb.ToString() : "(Логи пока пусты)";
    }

    public List<ModelEntry> ScanInstalledModels()
    {
        var list = new List<ModelEntry>();
        void ScanDir(string dir, string category)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                bool isStrata = file.EndsWith(".strata", StringComparison.OrdinalIgnoreCase);
                if (!file.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) &&
                    !isStrata &&
                    !file.EndsWith(".pth", StringComparison.OrdinalIgnoreCase))
                    continue;
                var fi = new FileInfo(file);
                string cat = isStrata ? "LLM (Strata)" : category;
                list.Add(new ModelEntry(cat, fi.Name, Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2), DescribeModel(fi.Name), fi.FullName));
            }
        }

        ScanDir(HubConfig.LlmModelsDir, "LLM (llama.cpp)");
        string cm = HubConfig.ComfyModelsDir;
        ScanDir(Path.Combine(cm, "diffusion_models"), "Diffusion / Video");
        ScanDir(Path.Combine(cm, "loras"), "LoRA");
        ScanDir(Path.Combine(cm, "text_encoders"), "Text Encoders");
        ScanDir(Path.Combine(cm, "vae"), "VAE");
        ScanDir(Path.Combine(cm, "latent_upscale_models"), "Upscalers");
        ScanDir(Path.Combine(cm, "upscale_models"), "Upscalers");
        return list.OrderBy(m => m.Category).ThenBy(m => m.Name).ToList();
    }

    private static int ComputeSafeMaxTokens(int desiredOutputTokens)
    {
        int rb = HubConfig.Current.LlmReasoningBudget;
        if (rb > 0)
            return Math.Max(desiredOutputTokens, rb + desiredOutputTokens);
        return Math.Max(desiredOutputTokens, 2600);
    }

    private static string ExtractLlmContent(JsonElement msgEl, string fallbackHint)
    {
        string raw = msgEl.TryGetProperty("content", out var cEl) ? (cEl.GetString() ?? "") : "";
        string clean = System.Text.RegularExpressions.Regex
            .Replace(raw, @"<think>.*?</think>\s*", "", System.Text.RegularExpressions.RegexOptions.Singleline)
            .Trim();
        int openThink = clean.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (openThink >= 0)
            clean = clean[..openThink].Trim();

        if (!string.IsNullOrWhiteSpace(clean))
            return clean;

        bool hadReasoning = msgEl.TryGetProperty("reasoning_content", out var rEl) && !string.IsNullOrWhiteSpace(rEl.GetString());
        if (hadReasoning)
            return fallbackHint;

        return "";
    }

    private static async Task<string> PostChatWithThinkingRecoveryAsync(
        HttpClient http,
        string endpointUrl,
        List<object> messages,
        int desiredOutputTokens,
        double temperature,
        double presencePenalty,
        string recoveryInstruction)
    {
        var body = new
        {
            messages,
            max_tokens = ComputeSafeMaxTokens(desiredOutputTokens),
            temperature,
            presence_penalty = presencePenalty,
            chat_template_kwargs = new { enable_thinking = false }
        };
        using var reqContent = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync(endpointUrl, reqContent);
        resp.EnsureSuccessStatusCode();
        string raw = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var msgEl = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
        string answer = ExtractLlmContent(msgEl, "");
        if (!string.IsNullOrWhiteSpace(answer))
            return answer;

        // Auto-recovery: if a thinking model exhausted max_tokens inside reasoning_content,
        // feed its own draft thoughts back and ask for ONLY the final output.
        string reasoning = msgEl.TryGetProperty("reasoning_content", out var rEl) ? (rEl.GetString() ?? "").Trim() : "";
        if (!string.IsNullOrWhiteSpace(reasoning))
        {
            string clipped = reasoning.Length > 2400 ? reasoning[^2400..] : reasoning;
            var retryMsgs = new List<object>(messages)
            {
                new { role = "assistant", content = clipped },
                new { role = "user", content = recoveryInstruction }
            };
            var retryBody = new
            {
                messages = retryMsgs,
                max_tokens = Math.Max(1400, desiredOutputTokens),
                temperature = 0.4,
                presence_penalty = 1.0,
                chat_template_kwargs = new { enable_thinking = false }
            };
            using var retryContent = new StringContent(JsonSerializer.Serialize(retryBody), Encoding.UTF8, "application/json");
            using var retryResp = await http.PostAsync(endpointUrl, retryContent);
            if (retryResp.IsSuccessStatusCode)
            {
                string retryRaw = await retryResp.Content.ReadAsStringAsync();
                using var retryDoc = JsonDocument.Parse(retryRaw);
                var retryMsg = retryDoc.RootElement.GetProperty("choices")[0].GetProperty("message");
                string recovered = ExtractLlmContent(retryMsg, "");
                if (!string.IsNullOrWhiteSpace(recovered))
                    return recovered;
            }
        }

        return "";
    }

    public async Task<string> EnhancePromptWithQwenAsync(
        string idea,
        string targetMode,
        Action<string>? onProgress = null,
        bool hasInputImage = false,
        bool hasLastImage = false,
        IReadOnlyList<(string Role, string Content)>? discussionHistory = null)
    {
        string endpointUrl = await EnsureDirectorLlmRunningAsync(onProgress);

        string systemInstruction = targetMode switch
        {
            "video_wan" when hasInputImage && hasLastImage =>
                """
                You are an expert prompt engineer for Wan 2.2 14B First-Last Frame Image-to-Video generation (4-5 seconds, no audio).
                The user provides BOTH a start frame and an end frame. Do NOT re-describe static appearance already visible in the images.
                Focus on the smooth continuous physical transition from start frame to end frame: natural body mechanics, facial expression progression, secondary motion (hair, fabric, reflections), and one explicit smooth camera movement (e.g. "slow dolly in", "slow cinematic arc", "smooth crane up", "locked-off tripod shot").
                Keep lighting consistent (never write "sudden lighting shift"). Do NOT describe audio.
                Write one concise, vivid English paragraph (3-4 sentences). Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            "video_wan" when hasInputImage =>
                """
                You are an expert prompt engineer for Wan 2.2 14B Image-to-Video (I2V, 4-5 seconds, no audio).
                The start frame ALREADY defines the character, outfit, and room. Do NOT re-describe static appearance!
                Write one concise, vivid English I2V paragraph (3-4 sentences) covering:
                1. Concrete chronological physical action unfolding start -> middle -> end over 4-5 seconds (body/hand movement, expressive face/gaze, hair/fabric physics).
                2. Subtle ambient micro-motion with stable consistent lighting.
                3. One explicit Wan 2.2 camera movement (e.g. "slow dolly in, camera moves slowly forward toward the subject", "slow cinematic arc", "rack focus", "gentle handheld motion", "locked-off tripod shot").
                Never include audio descriptions. Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            "video_wan" =>
                """
                You are an expert prompt engineer for Wan 2.2 14B Text-to-Video (T2V, 4-5 seconds, no audio).
                Translate and expand the user's idea into one vivid, cinematic English paragraph (3-4 sentences) covering:
                1. Shot framing, lighting (e.g. golden hour, chiaroscuro, Rembrandt lighting, cold neon, rim light, volumetric haze), and authentic camera/lens look (e.g. ARRI Alexa with Cooke Anamorphic, Sony Venice 2, 35mm film — or clean 3D/anime style if stylized).
                2. Subject & clean uncluttered environment with concrete details.
                3. One clear chronological action over 4-5 seconds + subtle micro-motion + one explicit smooth camera movement (e.g. "slow dolly in", "side tracking shot", "slow cinematic arc", "crane up", "rack focus", "handheld motion").
                Never describe audio. Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            "video_ltx" when hasInputImage =>
                """
                You are an expert prompt engineer for LTX-2.5 Image-to-Video WITH synchronized audio (4-5 seconds).
                The start frame already establishes the scene. Focus on concrete chronological action (start -> middle -> end), facial expression, natural physics, ONE explicit smooth camera movement, AND vivid synchronized sound effects / ambient audio matching the action.
                Write one concise English paragraph (3-4 sentences). Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            "video_ltx" =>
                """
                You are an expert prompt engineer for LTX-2.5 Text-to-Video WITH synchronized audio (4-5 seconds).
                Translate and expand the user's idea into one vivid English paragraph (3-5 sentences) combining: framing, lighting & lens look; concrete subject & chronological action + smooth camera movement; and explicit synchronized sound effects / ambient audio.
                Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            _ when hasInputImage =>
                """
                You are an expert prompt engineer for modern reference-based AI image editing (FLUX 3 Klein, Qwen-Image 2.1).
                Translate and expand the user's edit request into one crisp, natural English instruction (2-4 sentences) preserving the subject from the reference image while specifying the exact requested change in pose, outfit, setting, lighting, and optical depth of field.
                Output ONLY the final English prompt without quotes, labels, or explanations.
                """,
            _ =>
                """
                You are an expert prompt engineer for modern photorealistic and stylized AI image generators (FLUX 3 Klein, Z-Image Turbo, Qwen-Image 2.1).
                Translate and expand the user's idea into one detailed, natural English paragraph (3-4 sentences) covering framing & subject details, clean atmospheric environment & specific lighting, and camera/lens look (or art style if stylized).
                Output ONLY the final English prompt without quotes, labels, or explanations.
                """
        };

        var userPayload = new StringBuilder();
        userPayload.AppendLine($"Идея / черновик промпта: {idea}");
        if (discussionHistory is { Count: > 0 })
        {
            userPayload.AppendLine("\n=== УТОЧНЕНИЯ ИЗ ОБСУЖДЕНИЯ С РЕЖИССЁРОМ (ОБЯЗАТЕЛЬНО УЧЕСТЬ) ===");
            foreach (var (role, msg) in discussionHistory.TakeLast(10))
                userPayload.AppendLine($"{(role == "user" ? "Пользователь" : "Режиссёр")}: {msg}");
            userPayload.AppendLine("\nСобери итоговый, максимально точный английский промпт, строго учтя все пожелания из обсуждения.");
        }

        onProgress?.Invoke("Режиссёр собирает кинематографический промпт...");
        var msgs = new List<object>
        {
            new { role = "system", content = systemInstruction + "\n\nCRITICAL: Do NOT count words and do NOT rewrite drafts repeatedly. If you are a thinking model, keep internal thoughts to 2 short bullet points max, then immediately output ONLY the final English prompt." },
            new { role = "user", content = userPayload.ToString() }
        };
        string result = await PostChatWithThinkingRecoveryAsync(
            LongHttp,
            endpointUrl,
            msgs,
            desiredOutputTokens: 700,
            temperature: 0.65,
            presencePenalty: 1.1,
            recoveryInstruction: "Stop thinking and output ONLY the final English prompt paragraph now.");
        if (string.IsNullOrWhiteSpace(result))
            throw new InvalidOperationException("Thinking-модель потратила весь лимит токенов на внутренние размышления и не успела выдать промпт. Попробуй повторить запрос или выбери Instruct-модель для Режиссёра (например Gemma 4 26B / Cydonia 24B / Qwen3-Next Instruct).");
        return result;
    }

    public async Task<string> DiscussSinglePromptWithDirectorAsync(
        string targetMode,
        string currentPrompt,
        bool hasStartImage,
        bool hasEndImage,
        int durationSec,
        IReadOnlyList<(string Role, string Content)> chatHistory,
        string userMessage,
        Action<string>? onProgress = null)
    {
        string endpointUrl = await EnsureDirectorLlmRunningAsync(onProgress);
        onProgress?.Invoke("Режиссёр обдумывает сцену...");

        string modeDesc = targetMode switch
        {
            "video_ltx" => hasStartImage
                ? $"одиночного видео I2V со звуком (LTX-2.5, {durationSec} сек, по прикреплённому стартовому фото)"
                : $"одиночного видео T2V со звуком (LTX-2.5, {durationSec} сек, с нуля по тексту)",
            "video_wan" => hasStartImage && hasEndImage
                ? $"одиночного видео First→Last (Wan 2.2 14B, {durationSec} сек, плавный переход от стартового к конечному кадру, без звука)"
                : hasStartImage
                    ? $"одиночного видео I2V (Wan 2.2 14B, {durationSec} сек, оживление прикреплённого фото, без звука)"
                    : $"одиночного видео T2V (Wan 2.2 14B, {durationSec} сек, с нуля по тексту, без звука)",
            _ => hasStartImage
                ? "редактирования фото по референсу (FLUX 3 / Qwen-Image)"
                : "одиночного фото (FLUX 3 / Z-Image / Qwen-Image)"
        };

        string i2vHint = targetMode.StartsWith("video") && hasStartImage
            ? "ВАЖНО: у пользователя уже прикреплено стартовое фото (I2V), поэтому обсуждай в первую очередь физику движения, мимику, развитие за " + durationSec + " сек и конкретное движение камеры (slow dolly in, cinematic arc, rack focus, handheld, locked-off), а НЕ перепридумывай внешность с нуля."
            : "ВАЖНО: помоги заострить 3 слоя сцены: (1) конкретное действие и эмоцию, (2) движение камеры и ракурс, (3) свет и оптику/стиль" + (targetMode == "video_ltx" ? " + синхронный звук" : "") + ".";

        string systemPrompt = $"""
            Ты — опытный кинорежиссёр и промпт-инженер для {modeDesc} в Local AI Hub.
            Текущий черновик промпта пользователя:
            «{currentPrompt}»

            {i2vHint}

            Правила ответа (строго на русском, компактно 4–8 строк, без воды и общих фраз):
            - Если это начало обсуждения: коротко оцени черновик, предложи конкретное усиление (движение камеры, динамику действия за {durationSec} сек, свет/оптику) и задай РОВНО 1–2 коротких уточняющих вопроса, чтобы сцена стала острой и живой.
            - Если пользователь уже ответил или попросил правку: коротко зафиксируй обновлённую задумку (камера + действие + свет) и скажи: «Готово! Жми «✨ Собрать в промпт», и я вставлю готовый английский промпт в поле выше».
            - Если ты thinking-модель: думай МАКСИМАЛЬНО коротко (2–3 фразы), затем сразу пиши ответ пользователю на русском.
            """;

        var msgs = new List<object> { new { role = "system", content = systemPrompt } };
        foreach (var (role, content) in chatHistory.TakeLast(10))
            msgs.Add(new { role, content });
        msgs.Add(new { role = "user", content = userMessage });

        string reply = await PostChatWithThinkingRecoveryAsync(
            LongHttp,
            endpointUrl,
            msgs,
            desiredOutputTokens: 900,
            temperature: 0.65,
            presencePenalty: 1.2,
            recoveryInstruction: "Выдай короткий финальный ответ пользователю на русском языке (4–6 строк) без размышлений.");
        return string.IsNullOrWhiteSpace(reply)
            ? "⚠ Thinking-модель слишком долго размышляла и упёрлась в лимит токенов. Попробуй повторить сообщение или переключи модель Режиссёра на быструю Instruct-модель (например, Gemma 4 26B / Cydonia 24B / Qwen 3 4B)."
            : reply;
    }

    public static string MediaDirectorContextPath => HubConfig.DirectorContextPath;

    public string LoadMediaDirectorContext()
    {
        if (File.Exists(MediaDirectorContextPath))
            return File.ReadAllText(MediaDirectorContextPath, Encoding.UTF8);
        return "You are a director and prompt engineer for Local AI Hub (RTX 4080 16GB): FLUX 3 Klein, Z-Image Turbo, Qwen-Image 2.1, Wan 2.2 14B FP8 (SVI 2.0 Pro, FLUX 3 Bridge, First-Last Frame), LTX-2.5 Audio.";
    }

    public async Task<string> DiscussStoryWithDirectorAsync(
        string targetKind,
        string ideaRu,
        int stageCount,
        string? currentScenarioSummary,
        IReadOnlyList<(string Role, string Content)> chatHistory,
        string userMessage,
        string? endpointUrl = null)
    {
        string url = endpointUrl ?? await EnsureDirectorLlmRunningAsync();

        string kindRu = targetKind == "photo_story" ? "Фото-истории" : (targetKind == "video_ltx" ? "Видео-истории со звуком (LTX-2.5)" : "Видео-истории (Wan 2.2)");
        bool hasScenario = !string.IsNullOrWhiteSpace(currentScenarioSummary);

        string systemPrompt = hasScenario
            ? $"""
              Ты — опытный режиссёр-постановщик {kindRu} ({stageCount} этапов) в Local AI Hub.
              Общайся на русском языке, коротко и конкретно (4–8 строк), без воды и общих фраз.
              У пользователя УЖЕ собран сценарий (приведён ниже). Пользователь хочет обсудить его или изменить конкретный этап/стиль/действие.
              Предложи конкретные острые правки (что именно поменять в каком этапе, какой ракурс/действие добавить), либо задай 1 уточняющий вопрос, если правка неоднозначна.
              В конце коротко скажи: «Если план подходит — жми «✨ Обновить этапы», и я перепишу сценарий».

              === ТЕКУЩИЙ СЦЕНАРИЙ ===
              {currentScenarioSummary}
              """
            : $"""
              Ты — опытный режиссёр-постановщик {kindRu} ({stageCount} этапов) в Local AI Hub.
              Идея пользователя: «{ideaRu}».
              Главная проблема плохих сценариев — размытость («просто идёт», «красиво смотрит»). Твоя задача — сделать сюжет острым, визуально конкретным и живым!
              Правила ответа (строго на русском, компактно, 4–8 строк):
              - Если это начало обсуждения: кратко предложи конкретный каркас из {stageCount} битов (1 строка на этап) и задай РОВНО 2 коротких уточняющих вопроса (например: 1) точный визуальный стиль/эстетика, 2) конкретная деталь героя/кульминация/финал).
              - Если пользователь уже ответил на вопросы: коротко зафиксируй итоговую задумку по этапам и скажи «Готово! Жми «✨ Собрать сценарий», чтобы загрузить промпты в этапы».
              """;

        var msgs = new List<object> { new { role = "system", content = systemPrompt + "\n(Если ты thinking-модель: думай максимально кратко, 2–3 фразы, и сразу выдай ответ на русском.)" } };
        foreach (var (role, content) in chatHistory.TakeLast(8))
            msgs.Add(new { role, content });
        msgs.Add(new { role = "user", content = userMessage });

        string reply = await PostChatWithThinkingRecoveryAsync(
            LongHttp,
            url,
            msgs,
            desiredOutputTokens: 900,
            temperature: 0.65,
            presencePenalty: 1.2,
            recoveryInstruction: "Выдай короткий финальный ответ пользователю на русском языке (4–6 строк) без размышлений.");
        return string.IsNullOrWhiteSpace(reply)
            ? "⚠ Thinking-модель потратила лимит на внутренние размышления. Напиши короткий ответ или переключи LLM Режиссёра на Instruct-модель."
            : reply;
    }

    public async Task<GeneratedStoryScenario> GenerateStoryScenarioWithQwenAsync(
        string ideaRu,
        string targetKind,
        int stageCount,
        bool loopToStart,
        string orientationHint = "auto",
        IReadOnlyList<(string Role, string Content)>? discussionHistory = null,
        string? currentScenarioSummary = null,
        string? revisionInstruction = null,
        string? endpointUrl = null)
    {
        string url = endpointUrl ?? await EnsureDirectorLlmRunningAsync();

        stageCount = Math.Clamp(stageCount, 2, 8);
        string stackCtx = LoadMediaDirectorContext();

        string orientInstr = orientationHint switch
        {
            "9:16" => targetKind == "photo_story"
                ? "ВАЖНО: пользователь выбрал ВЕРТИКАЛЬНЫЙ формат — обязательно ставь \"size\": \"768x1024\"."
                : "ВАЖНО: пользователь выбрал ВЕРТИКАЛЬНЫЙ формат 9:16 — обязательно ставь \"size\": \"480x832\" и строй вертикальную композицию.",
            "16:9" => targetKind == "photo_story"
                ? "ВАЖНО: пользователь выбрал ГОРИЗОНТАЛЬНЫЙ формат 16:9 — обязательно ставь \"size\": \"1280x720\"."
                : "ВАЖНО: пользователь выбрал ГОРИЗОНТАЛЬНЫЙ формат 16:9 — обязательно ставь \"size\": \"832x480\".",
            "1:1" => targetKind == "photo_story"
                ? "ВАЖНО: пользователь выбрал КВАДРАТНЫЙ формат — обязательно ставь \"size\": \"1024x1024\"."
                : "ВАЖНО: пользователь выбрал КВАДРАТНЫЙ формат 1:1 — обязательно ставь \"size\": \"640x640\".",
            _ => ""
        };

        string schemaInstr = targetKind == "photo_story"
            ? $$"""
            Ты создаёшь сценарий для вкладки «Фото-история» из ровно {{stageCount}} этапов.
            {{orientInstr}}
            Сначала зафиксируй 3 замка (style_lock, character_lock, environment_lock) и повторяй style_lock в каждом промпте.
            Верни СТРОГО валидный JSON без пояснений до или после JSON:
            {
              "title_ru": "Короткое название истории на русском",
              "style_lock": "Exact English visual style phrase repeated in every prompt",
              "character_lock": "Exact English canonical character description",
              "environment_lock": "Exact English clean room/location & fixed lighting description",
              "engine": "flux3" или "qwen21",
              "size": "1024x1024" | "1024x768" | "768x1024" | "1280x720",
              "stages": [
                {
                  "prompt": "Detailed English prompt (50-80 words). Stage 1 establishes character, clean background, and style_lock. Stage 2+ starts with 'The same [character] from the reference image...' and keeps environment_lock + style_lock.",
                  "use_anchor_ref": true (для этапа 1 всегда false, для этапов 2+ обычно true),
                  "use_prev_ref": false (true только если нужно сохранить композицию/окружение прямо из предыдущего кадра),
                  "note_ru": "Короткое пояснение сцены и выбора референсов на русском (1 предложение)"
                }
              ]
            }
            """
            : $$"""
            Ты создаёшь сценарий для вкладки «Видео-история» ({{(targetKind == "video_ltx" ? "LTX-2.5 с синхронным звуком — обязательно описывай реалистичные звуки сцены в каждом промпте!" : "Wan 2.2 14B FP8 DynamicVRAM — без звука, фокус на выразительной актёрской игре, физике движения, камере и стабильном фоне")}}) из ровно {{stageCount}} видео-этапов + стартовый кадр Шага 0.
            {{orientInstr}}
            {{(loopToStart ? "ВАЖНО: пользователь хочет ЗАМКНУТЫЙ ЦИКЛ — у последнего этапа обязательно поставь ref_mode=\"prev_to_anchor\" и опиши плавное возвращение камеры и героя к стартовому кадру Шага 0." : "")}}
            Сначала зафиксируй 3 замка (style_lock, character_lock, environment_lock) и подбери negative_prompt под выбранный стиль (для мультяшного стиля обязательно добавь в negative_prompt 'photorealistic, live action, real photograph'!).
            Верни СТРОГО валидный JSON без пояснений до или после JSON:
            {
              "title_ru": "Короткое название видео-истории на русском",
              "style_lock": "Exact English style phrase repeated at the end of starter_prompt, every bridge_prompt, and every stage prompt",
              "character_lock": "Exact English canonical character description",
              "environment_lock": "Exact English clean uncluttered setting and fixed lighting (NO sudden lighting shifts, NO cluttered tiny monitor UI)",
              "negative_prompt": "Style-specific English negative prompt (for cartoon/3D animation MUST include 'photorealistic, live action, real photograph, morphing background, sudden lighting change, flickering, distorted anatomy, extra wings, blurry, watermark, text')",
              "engine": "{{(targetKind == "video_ltx" ? "ltx25" : "wan14b_fp8")}}",
              "size": "832x480" | "480x832" | "640x640" | "768x448",
              "duration_sec": 4 или 5,
              "starter_engine": "flux3" или "zimage" или "qwen21",
              "starter_prompt": "Detailed English STILL PHOTOGRAPH/RENDER prompt (55-85 words) for Step 0 anchor frame containing character_lock, clean environment_lock, expressive pose, and style_lock",
              "stages": [
                {
                  "prompt": "Hierarchical Wan 2.2 English video prompt (55-85 words): [Framing & fixed lighting] + [1 clear comedic/story beat unfolding chronologically start->middle->end over 4-5s] + [subtle background micro-motion] + [1 explicit smooth camera move] + [exact style_lock]{{(targetKind == "video_ltx" ? " + [synchronized sound effects]" : "")}}",
                  "ref_mode": "svi_pro" | "flux3_bridge" | "prev_only" | "prev_to_anchor" | "anchor_only",
                  "bridge_prompt": "ONLY when ref_mode is 'flux3_bridge': detailed English STILL FRAME prompt (45-75 words) for the exact opening moment (t=0) of this stage, explicitly referencing the character & style from the first reference image (Step 0) and the scene/pose/lighting from the second reference image (previous stage's last frame), ending with style_lock. Empty string \"\" for all other ref_modes.",
                  "note_ru": "Короткое пояснение комедийного/сюжетного бита и выбора ref_mode на русском (1 предложение)"
                }
              ]
            }
            Жёсткие правила для ref_mode на этапах 2+:
            - Для Wan 2.2 14B: по умолчанию ставь "svi_pro" (якорь Шага 0 + 5-кадровый хвост инерции движения — сохраняет и героя, и комнату!).
            - Ставь "flux3_bridge" (с обязательным bridge_prompt!), когда меняешь крупность плана (например, переход на крупный план выражения лица или обратно на средний план).
            - НИКОГДА не ставь "prev_only" после крупного плана (close-up), если герой отходит/улетает и открывается комната — иначе фон перерисуется в другую комнату!
            - НИКОГДА не пиши 'dramatic lighting shift' и не добавляй мелкие читаемые интерфейсы/тексты на фоне.
            """;

        string sharpnessRule = """
            АНТИ-ВОДА (ОБЯЗАТЕЛЬНО):
            - НЕ размывай сценарий общими фразами ("walks around", "looks nicely", "enjoys the moment").
            - Каждый этап обязан содержать: (1) чёткий ракурс камеры (close-up / medium shot / low-angle tracking shot), (2) конкретное физическое действие и взаимодействие с конкретным предметом, (3) чёткую эмоцию/мимику и визуальное развитие сюжета от этапа к этапу.
            - Строго соблюдай ВСЕ уточнения из диалога с пользователем (стиль, детали героя, правки конкретных этапов).
            """;

        string systemPrompt = stackCtx + "\n\n---\n\n" + sharpnessRule + "\n\n" + schemaInstr;

        var userPayload = new StringBuilder();
        userPayload.AppendLine($"Идея истории: {ideaRu}");
        userPayload.AppendLine($"Количество этапов: {stageCount}.");

        if (discussionHistory is { Count: > 0 })
        {
            userPayload.AppendLine("\n=== УТОЧНЕНИЯ ИЗ ДИАЛОГА С ПОЛЬЗОВАТЕЛЕМ (ОБЯЗАТЕЛЬНО УЧЕСТЬ) ===");
            foreach (var (role, msg) in discussionHistory.TakeLast(10))
                userPayload.AppendLine($"{(role == "user" ? "Пользователь" : "Режиссёр")}: {msg}");
        }

        if (!string.IsNullOrWhiteSpace(currentScenarioSummary))
        {
            userPayload.AppendLine("\n=== ТЕКУЩИЙ СЦЕНАРИЙ (ДО ПРАВКИ) ===");
            userPayload.AppendLine(currentScenarioSummary);
        }

        if (!string.IsNullOrWhiteSpace(revisionInstruction))
        {
            userPayload.AppendLine($"\n=== ЗАПРОС НА ПРАВКУ ===\n{revisionInstruction}");
            userPayload.AppendLine("Внеси запрошенные изменения в указанные этапы (или стиль), сохранив остальные удачные этапы и общую согласованность (style_lock, character_lock, environment_lock).");
        }

        var scenarioMsgs = new List<object>
        {
            new { role = "system", content = systemPrompt + "\n\n(If you are a thinking model: do NOT count words; keep <think> very concise, max 3-4 short lines, then immediately output the valid JSON.)" },
            new { role = "user", content = userPayload.ToString() }
        };
        string text = await PostChatWithThinkingRecoveryAsync(
            LongHttp,
            url,
            scenarioMsgs,
            desiredOutputTokens: 2600,
            temperature: 0.65,
            presencePenalty: 1.0,
            recoveryInstruction: "Output ONLY the valid JSON object now without any thinking or markdown.");
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Thinking-модель потратила лимит токенов на размышления и не успела вывести JSON сценария. Попробуй повторить или выбери Instruct-модель для Режиссёра.");

        // Extract JSON block cleanly even if fenced in ```json ... ```
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new InvalidOperationException($"Qwen вернула не JSON:\n{text}");
        string jsonOnly = text[start..(end + 1)];

        using var doc = JsonDocument.Parse(jsonOnly);
        var root = doc.RootElement;

        var scenario = new GeneratedStoryScenario
        {
            Kind = targetKind,
            TitleRu = root.TryGetProperty("title_ru", out var tEl) ? tEl.GetString() ?? "" : "",
            StyleLock = root.TryGetProperty("style_lock", out var slEl) ? slEl.GetString() ?? "" : "",
            CharacterLock = root.TryGetProperty("character_lock", out var clEl) ? clEl.GetString() ?? "" : "",
            EnvironmentLock = root.TryGetProperty("environment_lock", out var elEl) ? elEl.GetString() ?? "" : "",
            NegativePrompt = root.TryGetProperty("negative_prompt", out var npEl) ? npEl.GetString() ?? "" : "",
        };

        if (targetKind == "photo_story")
        {
            string eng = root.TryGetProperty("engine", out var eEl) ? eEl.GetString() ?? "flux3" : "flux3";
            scenario.Engine = eng is "flux3" or "qwen21" ? eng : "flux3";
            string sz = root.TryGetProperty("size", out var sEl) ? sEl.GetString() ?? "1024x1024" : "1024x1024";
            scenario.Size = orientationHint switch
            {
                "9:16" => "768x1024",
                "16:9" => "1280x720",
                "1:1" => "1024x1024",
                _ => sz is "1024x1024" or "1024x768" or "768x1024" or "1280x720" ? sz : "1024x1024"
            };
        }
        else
        {
            scenario.Engine = targetKind == "video_ltx" ? "ltx25" : "wan14b_fp8";
            string sz = root.TryGetProperty("size", out var sEl) ? sEl.GetString() ?? "832x480" : "832x480";
            scenario.Size = orientationHint switch
            {
                "9:16" => "480x832",
                "16:9" => "832x480",
                "1:1" => "640x640",
                _ => sz is "832x480" or "480x832" or "640x640" or "768x448" ? sz : "832x480"
            };
            int dur = root.TryGetProperty("duration_sec", out var dEl) && dEl.TryGetInt32(out int di) ? di : 4;
            scenario.DurationSec = dur is 3 or 4 or 5 ? dur : 4;
            string se = root.TryGetProperty("starter_engine", out var seEl) ? seEl.GetString() ?? "flux3" : "flux3";
            scenario.StarterEngine = se is "flux3" or "zimage" or "qwen21" ? se : "flux3";
            scenario.StarterPrompt = root.TryGetProperty("starter_prompt", out var spEl) ? spEl.GetString() ?? "" : "";
            scenario.UseStarterFrame = !string.IsNullOrWhiteSpace(scenario.StarterPrompt);
        }

        if (root.TryGetProperty("stages", out var stagesEl) && stagesEl.ValueKind == JsonValueKind.Array)
        {
            int idx = 1;
            foreach (var item in stagesEl.EnumerateArray())
            {
                string prompt = item.TryGetProperty("prompt", out var pEl) ? pEl.GetString() ?? "" : "";
                string bridgePrompt = item.TryGetProperty("bridge_prompt", out var bpEl) ? bpEl.GetString() ?? "" : "";
                string rm = item.TryGetProperty("ref_mode", out var rEl) ? rEl.GetString() ?? "svi_pro" : "svi_pro";
                if (rm is not ("svi_pro" or "flux3_bridge" or "prev_only" or "prev_to_anchor" or "anchor_only"))
                    rm = targetKind == "video_ltx" ? "flux3_bridge" : "svi_pro";
                bool useAnchor = item.TryGetProperty("use_anchor_ref", out var uaEl) && uaEl.ValueKind == JsonValueKind.True;
                bool usePrev = item.TryGetProperty("use_prev_ref", out var upEl) && upEl.ValueKind == JsonValueKind.True;
                if (idx == 1) { useAnchor = false; usePrev = false; bridgePrompt = ""; }
                string note = item.TryGetProperty("note_ru", out var nEl) ? nEl.GetString() ?? "" : "";

                scenario.Stages.Add(new GeneratedScenarioStage
                {
                    Index = idx++,
                    Prompt = prompt.Trim(),
                    BridgePrompt = rm == "flux3_bridge" ? bridgePrompt.Trim() : "",
                    RefMode = rm,
                    UseAnchorRef = useAnchor,
                    UsePrevRef = usePrev,
                    NoteRu = note.Trim()
                });
            }
        }

        if (scenario.Stages.Count == 0)
            throw new InvalidOperationException("Qwen вернула пустой список этапов.");

        if (loopToStart && targetKind != "photo_story" && scenario.Stages.Count >= 2)
            scenario.Stages[^1].RefMode = "prev_to_anchor";

        return scenario;
    }

    private static string DescribeModel(string fileName) => fileName.ToLowerInvariant() switch
    {
        var n when n.Contains("qwen3.8") && n.Contains("hauhaucs") => "Qwen 3.8 27B Dense — HauhauCS Aggressive (свободная, 100% в VRAM, Q3_K_P)",
        var n when n.Contains("qwen3.8") => "Qwen 3.8 27B Dense — новое поколение (глубокая логика и код)",
        var n when n.Contains("hauhaucs") => "Qwen 3.6 35B MoE — HauhauCS Aggressive (свободная, без цензуры)",
        var n when n.Contains("heretic") => "Qwen 3.6 35B MoE — Heretic (свободная, сохраняет точность в коде)",
        var n when n.Contains("qwen3.6") => "Текстовая LLM 35B MoE — оригинал Unsloth (чат, код, Claude Desktop)",
        var n when n.Contains("z_image_turbo") => "Быстрая генерация фото с нуля (T2I, 8 шагов, Apache 2.0)",
        var n when n.Contains("flux3-image-klein") => "Топ-универсал: фото до 4K, точечное редактирование, до 10 референсов",
        var n when n.Contains("qwen_image_2.1") && !n.Contains("vae") => "Дизайн, чёткий текст, редактирование и прозрачный фон (RGBA)",
        var n when n.Contains("ltx-2.5-22b") => "Видео + синхронный звук за один проход (T2V / I2V / мульти-сцены)",
        var n when n.Contains("wan2.2_t2v_high_noise_14b_fp8") => "Кино-видео T2V 14B FP8 Scaled — DynamicVRAM + аппаратный FP8 (High Noise)",
        var n when n.Contains("wan2.2_t2v_low_noise_14b_fp8") => "Детализация видео T2V 14B FP8 Scaled — DynamicVRAM (Low Noise)",
        var n when n.Contains("wan2.2_i2v_high_noise_14b_fp8") => "Оживление фото I2V 14B FP8 Scaled — DynamicVRAM + аппаратный FP8 (High Noise)",
        var n when n.Contains("wan2.2_i2v_low_noise_14b_fp8") => "Детализация оживления I2V 14B FP8 Scaled — DynamicVRAM (Low Noise)",
        var n when n.Contains("wan2.2_ti2v_5b") => "Лёгкое быстрое видео T2V / I2V (для быстрых черновиков)",
        var n when n.Contains("wan2.2-t2v-a14b-highnoise-q6") => "Кино-видео T2V 14B Q6_K — максимум деталей (High Noise)",
        var n when n.Contains("wan2.2-t2v-a14b-lownoise-q6") => "Детализация видео T2V 14B Q6_K (пара Low Noise к High)",
        var n when n.Contains("wan2.2-i2v-a14b-highnoise-q6") => "Оживление фото I2V 14B Q6_K — максимум деталей (High Noise)",
        var n when n.Contains("wan2.2-i2v-a14b-lownoise-q6") => "Детализация оживления I2V 14B Q6_K (пара Low Noise к High)",
        var n when n.Contains("wan2.2-t2v-a14b-highnoise") => "Кино-видео по тексту 14B Q4_K_M (High Noise, в паре с Low + Lightning)",
        var n when n.Contains("wan2.2-t2v-a14b-lownoise") => "Детализация видео T2V 14B Q4_K_M (пара Low Noise к High Noise)",
        var n when n.Contains("wan2.2-i2v-a14b-highnoise") => "Оживление фото в кино-видео 14B Q4_K_M (High Noise, в паре с Low)",
        var n when n.Contains("wan2.2-i2v-a14b-lownoise") => "Детализация оживления фото I2V 14B Q4_K_M (пара Low Noise к High Noise)",
        var n when n.Contains("svi_v2_pro") => "SVI 2.0 Pro LoRA — анти-дрейф и бесшовное продолжение цепочек Wan 2.2 I2V",
        var n when n.Contains("lightx2v_4steps") => "Ускоритель Wan 2.2 14B с 20 шагов до 4 шагов (CFG 1.0)",
        var n when n.Contains("gemma4-12b") => "Текстовый энкодер для LTX-2.5",
        var n when n.Contains("gemma4_e2b") => "Улучшатель промптов для LTX-2.5",
        var n when n.Contains("umt5_xxl") => "Текстовый энкодер для Wan 2.2 (5B и 14B)",
        var n when n.Contains("qwen3vl_8b") => "Энкодер для Qwen-Image 2.1",
        var n when n.Contains("qwen3vl_4b") => "Энкодер для FLUX 3 Klein",
        var n when n.Contains("qwen_3_4b") => "Текстовый энкодер для Z-Image Turbo",
        var n when n.Contains("ltx-2.5-audio-vae") => "Аудио-декодер (звук) для LTX-2.5",
        var n when n.Contains("ltx-2.5-video-vae") => "Видео-VAE для LTX-2.5",
        var n when n.Contains("ltx-2.5-latent-spatial-upscaler") => "Латентный x2-апскейлер для LTX-2.5",
        var n when n.Contains("ultrasharp") => "Увеличение резкости фото ×4 (апскейлер для SwarmUI и ComfyUI)",
        var n when n.Contains("wan_2.1_vae") => "Видео-VAE для Wan 2.2 14B",
        var n when n.Contains("wan2.2_vae") => "Видео-VAE для Wan 2.2 5B",
        var n when n.Contains("flux2-vae") => "VAE для FLUX 3 Klein",
        var n when n.Contains("qwen_image_2.1_vae") => "RGBA-VAE для Qwen-Image 2.1",
        var n when n.Contains("ae.safetensors") => "VAE для Z-Image Turbo",
        _ => "Вспомогательный файл модели"
    };

    public static bool IsSafeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    public static bool OpenSafeUrl(string? url)
    {
        if (!IsSafeHttpUrl(url)) return false;
        OpenExternal(url!.Trim());
        return true;
    }

    public static void OpenExternal(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        string trimmed = target.Trim();

        // Block UNC paths (\\server\share) and non-HTTP/HTTPS URI schemes (e.g. file://, ms-msdt:, powershell:)
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return;

        bool hasScheme = trimmed.Contains("://", StringComparison.Ordinal)
            || (trimmed.IndexOf(':') is int c && c > 1 && trimmed[..c].All(ch => char.IsLetterOrDigit(ch) || ch is '+' or '-' or '.'));
        if (hasScheme && !IsSafeHttpUrl(trimmed))
            return;

        if (OperatingSystem.IsMacOS())
        {
            var psi = new ProcessStartInfo { FileName = "open", UseShellExecute = false };
            psi.ArgumentList.Add(trimmed);
            Process.Start(psi);
            return;
        }
        if (OperatingSystem.IsLinux())
        {
            var psi = new ProcessStartInfo { FileName = "xdg-open", UseShellExecute = false };
            psi.ArgumentList.Add(trimmed);
            Process.Start(psi);
            return;
        }
        Process.Start(new ProcessStartInfo { FileName = trimmed, UseShellExecute = true });
    }

    private static async Task<GpuMetrics?> QueryGpuAsync()
    {
        if (OperatingSystem.IsMacOS())
            return await QueryMacAppleSiliconAsync();

        if (!_nvidiaSmiMissing)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=name,memory.used,memory.total,utilization.gpu,temperature.gpu --format=csv,noheader,nounits",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p is not null)
                {
                    string line = (await p.StandardOutput.ReadToEndAsync()).Trim();
                    await p.WaitForExitAsync();
                    var parts = line.Split(',').Select(s => s.Trim()).ToArray();
                    if (parts.Length >= 5 &&
                        int.TryParse(parts[1], CultureInfo.InvariantCulture, out int memUsed) &&
                        int.TryParse(parts[2], CultureInfo.InvariantCulture, out int memTotal) &&
                        int.TryParse(parts[3], CultureInfo.InvariantCulture, out int utilPct) &&
                        double.TryParse(parts[4], CultureInfo.InvariantCulture, out double tempC))
                    {
                        return new GpuMetrics(parts[0], memUsed, memTotal, utilPct, tempC);
                    }
                }
            }
            catch
            {
                _nvidiaSmiMissing = true;
            }
        }

        if (OperatingSystem.IsLinux())
            return await QueryLinuxAmdGpuAsync();
        if (OperatingSystem.IsWindows())
            return QueryWindowsNonNvidiaGpu();
        return null;
    }

    private static bool _nvidiaSmiMissing;
    private static (string Name, long DedicatedBytes)? _cachedWinGpuHardware;
    private static bool _winGpuProbed;

    public static int EstimateWindowsVulkanGpuVramMiB(string gpuName, long dedicatedBytes, double systemRamGB)
    {
        double dedicatedGB = dedicatedBytes / (1024.0 * 1024.0 * 1024.0);
        // Discrete Intel Arc (e.g., B580 12 GB, A770 16 GB) or AMD Radeon RX (8-24 GB)
        if (dedicatedGB >= 3.5)
            return (int)Math.Round(dedicatedGB * 1024.0);

        // Integrated UMA GPU (Intel Arc 140V / 130V / Iris Xe, AMD Radeon 780M / 890M / 8060S):
        // Windows WDDM exposes 50% of system RAM as shared GPU memory for Vulkan compute.
        if (systemRamGB >= 8)
        {
            double sharedGB = Math.Clamp(Math.Round(systemRamGB * 0.5, 1), 4.0, 48.0);
            return (int)Math.Round(sharedGB * 1024.0);
        }

        return dedicatedBytes > 0 ? (int)Math.Round(dedicatedBytes / (1024.0 * 1024.0)) : 0;
    }

    private static GpuMetrics? QueryWindowsNonNvidiaGpu()
    {
        try
        {
            if (!_winGpuProbed)
            {
                _winGpuProbed = true;
                _cachedWinGpuHardware = ProbeWindowsDisplayAdapterFromRegistry();
            }

            if (_cachedWinGpuHardware is null) return null;
            var (name, dedicatedBytes) = _cachedWinGpuHardware.Value;
            var (ramUsedGB, ramTotalGB) = QueryRam();
            int totalMiB = EstimateWindowsVulkanGpuVramMiB(name, dedicatedBytes, ramTotalGB);
            if (totalMiB <= 0) return null;

            // Estimate active UMA footprint when llama-server is running, otherwise lightweight baseline
            bool isUma = dedicatedBytes < 3_500_000_000L;
            int usedMiB = isUma
                ? (int)Math.Round(Math.Min(ramUsedGB * 0.25, totalMiB / 1024.0) * 1024.0)
                : 0;
            return new GpuMetrics(name, usedMiB, totalMiB, 0, 0);
        }
        catch
        {
            return null;
        }
    }

    private static (string Name, long DedicatedBytes)? ProbeWindowsDisplayAdapterFromRegistry()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var classKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey is null) return null;

            (string Name, long DedicatedBytes, int Priority)? best = null;
            foreach (string subName in classKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                using var sub = classKey.OpenSubKey(subName);
                if (sub is null) continue;

                string desc = sub.GetValue("DriverDesc") as string ?? "";
                if (string.IsNullOrWhiteSpace(desc)) continue;
                string upper = desc.ToUpperInvariant();
                if (upper.Contains("BASIC DISPLAY") || upper.Contains("REMOTE") || upper.Contains("PARSEC") || upper.Contains("VIRTUAL"))
                    continue;

                long memBytes = ReadRegistryQwordOrDword(sub, "HardwareInformation.qwMemorySize");
                if (memBytes <= 0)
                    memBytes = ReadRegistryQwordOrDword(sub, "HardwareInformation.MemorySize");

                int priority = 10;
                if (upper.Contains("ARC") || upper.Contains("RADEON RX")) priority = 100;
                else if (upper.Contains("AMD") || upper.Contains("RADEON")) priority = 80;
                else if (upper.Contains("INTEL")) priority = 70;
                if (memBytes >= 4L * 1024 * 1024 * 1024) priority += 25;

                if (best is null || priority > best.Value.Priority || (priority == best.Value.Priority && memBytes > best.Value.DedicatedBytes))
                    best = (desc.Trim(), memBytes, priority);
            }

            return best is null ? null : (best.Value.Name, best.Value.DedicatedBytes);
        }
        catch
        {
            return null;
        }
    }

    private static long ReadRegistryQwordOrDword(Microsoft.Win32.RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName);
        return raw switch
        {
            long l when l > 0 => l,
            int i when i > 0 => i,
            uint u when u > 0 => u,
            byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
            byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
            _ => 0
        };
    }

    private static async Task<GpuMetrics?> QueryLinuxAmdGpuAsync()
    {
        try
        {
            if (!Directory.Exists("/sys/class/drm")) return null;
            foreach (string cardDir in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
            {
                string devDir = Path.Combine(cardDir, "device");
                string vramTotalFile = Path.Combine(devDir, "mem_info_vram_total");
                if (!File.Exists(vramTotalFile)) continue;

                if (!long.TryParse((await File.ReadAllTextAsync(vramTotalFile)).Trim(), out long totalBytes) || totalBytes <= 0)
                    continue;
                long usedBytes = 0;
                string vramUsedFile = Path.Combine(devDir, "mem_info_vram_used");
                if (File.Exists(vramUsedFile))
                    long.TryParse((await File.ReadAllTextAsync(vramUsedFile)).Trim(), out usedBytes);

                int utilPct = 0;
                string busyFile = Path.Combine(devDir, "gpu_busy_percent");
                if (File.Exists(busyFile))
                    int.TryParse((await File.ReadAllTextAsync(busyFile)).Trim(), out utilPct);

                string gpuName = "AMD Radeon GPU (Linux DRM)";
                string rocmName = (await RunQuickCmdAsync("rocm-smi", "--showproductname --csv")).Trim();
                if (!string.IsNullOrWhiteSpace(rocmName))
                {
                    string? parsed = rocmName.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Skip(1).FirstOrDefault()?.Split(',').LastOrDefault()?.Trim();
                    if (!string.IsNullOrWhiteSpace(parsed))
                        gpuName = parsed.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? parsed : $"AMD {parsed}";
                }

                return new GpuMetrics(
                    gpuName,
                    (int)Math.Round(usedBytes / (1024.0 * 1024.0)),
                    (int)Math.Round(totalBytes / (1024.0 * 1024.0)),
                    utilPct,
                    0);
            }
        }
        catch { }
        return null;
    }

    private static async Task<GpuMetrics?> QueryMacAppleSiliconAsync()
    {
        try
        {
            string brand = (await RunQuickCmdAsync("sysctl", "-n machdep.cpu.brand_string")).Trim();
            if (string.IsNullOrWhiteSpace(brand))
                brand = "Apple Silicon";

            var (ramUsedGB, ramTotalGB) = QueryRamMac();
            double metalBudgetGB = HardwareAdvisor.EstimateAppleMetalVramGB(ramTotalGB);
            int budgetMiB = (int)Math.Round(metalBudgetGB * 1024.0);
            int usedMiB = (int)Math.Round(Math.Min(ramUsedGB, metalBudgetGB) * 1024.0);

            return new GpuMetrics(brand, usedMiB, budgetMiB, 0, 0);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> RunQuickCmdAsync(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "";
            string output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return output;
        }
        catch { return ""; }
    }

    private static string RunQuickCmdSync(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return "";
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            return output;
        }
        catch { return ""; }
    }

    // ---- Cross-platform RAM & TCP port-to-PID helpers ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static (double usedGB, double totalGB) QueryRam()
    {
        if (OperatingSystem.IsMacOS())
            return QueryRamMac();
        if (OperatingSystem.IsLinux())
            return QueryRamLinux();

        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem)) return (0, 0);
        double total = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
        double avail = mem.ullAvailPhys / (1024.0 * 1024 * 1024);
        return (Math.Round(total - avail, 1), Math.Round(total, 1));
    }

    private static (double usedGB, double totalGB) QueryRamMac()
    {
        try
        {
            string memStr = RunQuickCmdSync("sysctl", "-n hw.memsize").Trim();
            if (!ulong.TryParse(memStr, out ulong totalBytes) || totalBytes == 0)
                return (0, 0);
            double totalGB = totalBytes / (1024.0 * 1024 * 1024);

            string vmOut = RunQuickCmdSync("vm_stat", "");
            long pageSize = 16384; // Apple Silicon default 16 KB page
            var psMatch = System.Text.RegularExpressions.Regex.Match(vmOut, @"page size of (\d+) bytes");
            if (psMatch.Success && long.TryParse(psMatch.Groups[1].Value, out long ps))
                pageSize = ps;

            long ParsePages(string label)
            {
                var m = System.Text.RegularExpressions.Regex.Match(vmOut, $@"{label}:\s+(\d+)\.");
                return m.Success && long.TryParse(m.Groups[1].Value, out long v) ? v : 0;
            }

            long usedPages = ParsePages("Pages active") + ParsePages("Pages wired down") + ParsePages("Pages occupied by compressor");
            double usedGB = (usedPages * (double)pageSize) / (1024.0 * 1024 * 1024);
            return (Math.Round(Math.Clamp(usedGB, 0, totalGB), 1), Math.Round(totalGB, 1));
        }
        catch { return (0, 0); }
    }

    private static (double usedGB, double totalGB) QueryRamLinux()
    {
        try
        {
            if (!File.Exists("/proc/meminfo")) return (0, 0);
            return ParseLinuxMemInfo(File.ReadAllText("/proc/meminfo"));
        }
        catch { return (0, 0); }
    }

    public static (double usedGB, double totalGB) ParseLinuxMemInfo(string meminfoContent)
    {
        if (string.IsNullOrWhiteSpace(meminfoContent)) return (0, 0);
        long totalKb = 0, availKb = 0, freeKb = 0;
        foreach (string line in meminfoContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                long.TryParse(System.Text.RegularExpressions.Regex.Match(line, @"\d+").Value, out totalKb);
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                long.TryParse(System.Text.RegularExpressions.Regex.Match(line, @"\d+").Value, out availKb);
            else if (line.StartsWith("MemFree:", StringComparison.Ordinal))
                long.TryParse(System.Text.RegularExpressions.Regex.Match(line, @"\d+").Value, out freeKb);
        }
        if (totalKb <= 0) return (0, 0);
        long effectiveAvail = availKb > 0 ? availKb : freeKb;
        double totalGB = totalKb / (1024.0 * 1024.0);
        double usedGB = Math.Max(0, (totalKb - effectiveAvail) / (1024.0 * 1024.0));
        return (Math.Round(usedGB, 1), Math.Round(totalGB, 1));
    }

    public static HashSet<int> ParseSsListeningPids(string ssOutput, IReadOnlyCollection<int> ports)
    {
        var pids = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(ssOutput) || ports.Count == 0) return pids;
        var portSet = new HashSet<int>(ports);
        foreach (string line in ssOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            bool portMatched = false;
            foreach (int p in portSet)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(line, $@":{p}(?:\s|$)"))
                {
                    portMatched = true;
                    break;
                }
            }
            if (!portMatched) continue;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, @"pid=(\d+)"))
            {
                if (int.TryParse(m.Groups[1].Value, out int pid) && pid > 1)
                    pids.Add(pid);
            }
        }
        return pids;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public byte localPort1, localPort2, localPort3, localPort4;
        public uint remoteAddr;
        public byte remotePort1, remotePort2, remotePort3, remotePort4;
        public int owningPid;
        public int LocalPort => (localPort1 << 8) + localPort2;
    }

    private static void KillListeningPids(int[] ports)
    {
        var pids = new HashSet<int>();
        if (!OperatingSystem.IsWindows())
        {
            foreach (int port in ports)
            {
                string outText = RunQuickCmdSync("lsof", $"-ti tcp:{port} -sTCP:LISTEN");
                foreach (string line in outText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(line.Trim(), out int pid) && pid > 1)
                        pids.Add(pid);
                }
            }
            if (pids.Count == 0 && OperatingSystem.IsLinux())
            {
                string ssOut = RunQuickCmdSync("ss", "-tlnp");
                foreach (int pid in ParseSsListeningPids(ssOut, ports))
                    pids.Add(pid);
            }
            foreach (int pid in pids)
            {
                try { using var proc = Process.GetProcessById(pid); proc.Kill(entireProcessTree: true); } catch { }
            }
            return;
        }

        var portSet = new HashSet<int>(ports);
        const int AF_INET = 2;
        const int TCP_TABLE_OWNER_PID_LISTENER = 3;

        int buffSize = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref buffSize, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
        IntPtr buff = Marshal.AllocHGlobal(buffSize);
        try
        {
            if (GetExtendedTcpTable(buff, ref buffSize, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0) == 0)
            {
                int count = Marshal.ReadInt32(buff);
                IntPtr rowPtr = IntPtr.Add(buff, 4);
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < count; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                    if (portSet.Contains(row.LocalPort) && row.owningPid > 4)
                    {
                        pids.Add(row.owningPid);
                    }
                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buff);
        }

        foreach (int pid in pids)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                proc.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }
}
