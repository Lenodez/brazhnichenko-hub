using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalAIHub.Services;

public sealed record RalphTaskItem(string TaskId, string Title, bool Done, int LineIndex);

public sealed class RalphStepLog
{
    public string TimestampUtc { get; set; } = "";
    public string Stage { get; set; } = "";
    public string Label { get; set; } = "";
    public double ElapsedSec { get; set; }
    public int ExitCode { get; set; }
    public int ToolCalls { get; set; }
    public int ToolErrors { get; set; }
    public int HmmCount { get; set; }
    public int ReasoningChars { get; set; }
    public bool? TestGatePassed { get; set; }
    public string? Verdict { get; set; }
    public string? Note { get; set; }
}

public sealed class RalphQueueJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string FeatureSlug { get; set; } = "feature";
    public string RepoPath { get; set; } = "";
    public string WorktreePath { get; set; } = "";
    public string Branch { get; set; } = "";
    public string BaseSha { get; set; } = "";
    public string Goal { get; set; } = "";
    public bool HybridFromSpec { get; set; }
    public string? ExternalSpecDir { get; set; }
    public bool PauseAfterStage1 { get; set; } = true;
    public bool UseWorktree { get; set; } = true;
    public bool AutoStartEngine { get; set; } = true;
    public string TestCommand { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string ThinkingLevel { get; set; } = "low";
    public int TimeoutSec { get; set; } = 480;
    public int MaxTaskRetries { get; set; } = 2;
    public int MaxFixCycles { get; set; } = 2;
    public string Stage { get; set; } = "stage1_pm"; // stage1_pm | stage2_dev | stage3_qa | stage4_review | done
    public string Status { get; set; } = "QUEUED";   // QUEUED | RUNNING | WAIT_APPROVAL | NEEDS_HUMAN | DONE | FAILED | STOPPED
    public int FixCycles { get; set; }
    public int TasksCompleted { get; set; }
    public int TasksTotal { get; set; }
    public bool WorkspacePrepared { get; set; }
    public string CurrentSubtask { get; set; } = "";
    public string? Error { get; set; }
    public string? ReviewVerdict { get; set; }
    public double LastDecodeTokS { get; set; }
    public double LastKvReusePct { get; set; }
    public double? LastMtpAcceptPct { get; set; }
    public string CreatedAtUtc { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    public string UpdatedAtUtc { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
    public List<RalphStepLog> History { get; set; } = [];
}

public sealed record PiRunResult(
    int ExitCode,
    bool TimedOut,
    double ElapsedSec,
    int ToolCalls,
    int ToolErrors,
    int HmmCount,
    int ReasoningChars,
    string Answer,
    List<string> Errors,
    string StderrTail);

/// <summary>
/// Single-GPU Spec-Driven Sequential Agent Pipeline (Ralph Loop / 4-Stage Assembly Line)
/// built natively in .NET over stateless `pi -p --no-session --tools ...` + local Strata/llama.cpp.
/// 100% UI-agnostic so Desktop WPF, MCP Server, and CrossPlatform Web UI share the exact same engine.
/// </summary>
public sealed class RalphPipelineService
{
    public static readonly string[] Stage1AllowedGlobs =
    [
        ".pipeline/SPEC.md",
        ".pipeline/TASKS.md"
    ];

    public static readonly string[] DefaultTestGlobs =
    [
        "tests/",
        "test/",
        "__tests__/",
        "*.test.*",
        "*.spec.*",
        "test_*.py",
        "*_test.py",
        "*Tests.cs"
    ];

    private static readonly Regex TaskLineRegex = new(
        @"^(\s*-\s*)\[([ xX])\]\s*(?:([A-Za-z0-9_-]+)\s*:\s*)?(.+?)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex HmmRegex = new(@"\bhmm+\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex VerdictLineRegex = new(
        @"^\s*(?:\*\*)?STATUS(?:\*\*)?\s*:\s*(APPROVED|CHANGES_REQUESTED)\b",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly object QueueFileLock = new();

    private CancellationTokenSource? _runCts;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public event Action<string>? LogReceived;
    public event Action? StateChanged;

    public bool IsRunning => _runGate.CurrentCount == 0;
    public string? ActiveJobId { get; private set; }

    public static string GetDefaultQueuePath() =>
        Path.Combine(HubConfig.ConfigDir, "pipeline-queue.json");

    public static string GetStagedSpecsRoot() =>
        Path.Combine(HubConfig.ConfigDir, "pipeline-specs");

    // ==================== QUEUE PERSISTENCE ====================

    public static List<RalphQueueJob> LoadQueue(string? overridePath = null)
    {
        string path = string.IsNullOrWhiteSpace(overridePath) ? GetDefaultQueuePath() : overridePath;
        lock (QueueFileLock)
        {
            try
            {
                if (!File.Exists(path)) return [];
                string raw = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<List<RalphQueueJob>>(raw, JsonOpts) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public static void SaveQueue(List<RalphQueueJob> jobs, string? overridePath = null)
    {
        string path = string.IsNullOrWhiteSpace(overridePath) ? GetDefaultQueuePath() : overridePath;
        lock (QueueFileLock)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            HubConfig.AtomicWriteText(path, JsonSerializer.Serialize(jobs, JsonOpts));
        }
    }

    public static RalphQueueJob EnqueueJob(
        string repoPath,
        string featureSlug,
        string goal,
        bool hybridFromSpec = false,
        string? externalSpecDir = null,
        string? inlineSpecMarkdown = null,
        string? inlineTasksMarkdown = null,
        bool pauseAfterStage1 = true,
        bool useWorktree = true,
        bool autoStartEngine = true,
        string? testCommand = null,
        string? modelId = null,
        string thinkingLevel = "low",
        int maxFixCycles = 2,
        string? initTemplate = "auto",
        string? overrideQueuePath = null)
    {
        if (string.IsNullOrWhiteSpace(repoPath))
            throw new ArgumentException("Укажи рабочую папку проекта (можно новую — git создастся автоматически).", nameof(repoPath));
        string fullRepo = Path.GetFullPath(repoPath.Trim());
        EnsureGitRepositoryInitialized(fullRepo, initTemplate ?? "auto", goal);

        string slug = Slugify(string.IsNullOrWhiteSpace(featureSlug) ? "feature" : featureSlug);
        string id = Guid.NewGuid().ToString("N")[..8];

        string? resolvedSpecDir = string.IsNullOrWhiteSpace(externalSpecDir) ? null : Path.GetFullPath(externalSpecDir.Trim());

        if (!string.IsNullOrWhiteSpace(inlineSpecMarkdown) || !string.IsNullOrWhiteSpace(inlineTasksMarkdown))
        {
            string stageDir = Path.Combine(GetStagedSpecsRoot(), $"{slug}-{id}");
            Directory.CreateDirectory(stageDir);
            if (!string.IsNullOrWhiteSpace(inlineSpecMarkdown))
                File.WriteAllText(Path.Combine(stageDir, "SPEC.md"), inlineSpecMarkdown.Trim() + "\n", Encoding.UTF8);
            if (!string.IsNullOrWhiteSpace(inlineTasksMarkdown))
                File.WriteAllText(Path.Combine(stageDir, "TASKS.md"), inlineTasksMarkdown.Trim() + "\n", Encoding.UTF8);
            resolvedSpecDir = stageDir;
            hybridFromSpec = true;
        }

        if (!hybridFromSpec && string.IsNullOrWhiteSpace(goal))
            throw new ArgumentException("Укажи описание задачи (Goal) или включи гибридный режим с готовым SPEC.md / TASKS.md.");

        if (hybridFromSpec)
        {
            string checkDir = resolvedSpecDir ?? Path.Combine(fullRepo, ".pipeline");
            if (!File.Exists(Path.Combine(checkDir, "SPEC.md")) || !File.Exists(Path.Combine(checkDir, "TASKS.md")))
            {
                throw new FileNotFoundException(
                    $"Для гибридного режима нужны оба файла SPEC.md и TASKS.md в {checkDir}.");
            }
        }

        string effectiveTestCmd = string.IsNullOrWhiteSpace(testCommand)
            ? DetectTestCommand(fullRepo)
            : testCommand.Trim();

        var job = new RalphQueueJob
        {
            Id = id,
            FeatureSlug = slug,
            RepoPath = fullRepo,
            Goal = (goal ?? "").Trim(),
            HybridFromSpec = hybridFromSpec,
            ExternalSpecDir = resolvedSpecDir,
            PauseAfterStage1 = pauseAfterStage1,
            UseWorktree = useWorktree,
            AutoStartEngine = autoStartEngine,
            TestCommand = effectiveTestCmd,
            ModelId = (modelId ?? "").Trim(),
            ThinkingLevel = string.IsNullOrWhiteSpace(thinkingLevel) ? "low" : thinkingLevel.Trim().ToLowerInvariant(),
            MaxFixCycles = Math.Clamp(maxFixCycles, 1, 5),
            Stage = hybridFromSpec ? "stage2_dev" : "stage1_pm",
            Status = "QUEUED",
            CreatedAtUtc = UtcNow(),
            UpdatedAtUtc = UtcNow()
        };

        var jobs = LoadQueue(overrideQueuePath);
        jobs.Add(job);
        SaveQueue(jobs, overrideQueuePath);
        return job;
    }

    public bool ApproveOrResumeJob(string jobId, bool resetFixCycles = false, string? overrideQueuePath = null)
    {
        var jobs = LoadQueue(overrideQueuePath);
        var job = jobs.FirstOrDefault(j => j.Id.Equals(jobId, StringComparison.OrdinalIgnoreCase));
        if (job is null) return false;

        if (job.Status is "WAIT_APPROVAL" or "NEEDS_HUMAN" or "STOPPED" or "FAILED")
        {
            if (resetFixCycles) job.FixCycles = 0;
            job.Error = null;
            job.Status = "QUEUED";
            job.UpdatedAtUtc = UtcNow();
            SaveQueue(jobs, overrideQueuePath);
            StateChanged?.Invoke();
            return true;
        }
        return false;
    }

    public bool MoveJobUp(string jobId, string? overrideQueuePath = null)
    {
        var jobs = LoadQueue(overrideQueuePath);
        int idx = jobs.FindIndex(j => j.Id.Equals(jobId, StringComparison.OrdinalIgnoreCase));
        if (idx <= 0) return false;
        (jobs[idx - 1], jobs[idx]) = (jobs[idx], jobs[idx - 1]);
        SaveQueue(jobs, overrideQueuePath);
        StateChanged?.Invoke();
        return true;
    }

    public bool RemoveJob(string jobId, string? overrideQueuePath = null)
    {
        if (string.Equals(ActiveJobId, jobId, StringComparison.OrdinalIgnoreCase) && IsRunning)
            return false;
        var jobs = LoadQueue(overrideQueuePath);
        int removed = jobs.RemoveAll(j => j.Id.Equals(jobId, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveQueue(jobs, overrideQueuePath);
            StateChanged?.Invoke();
            return true;
        }
        return false;
    }

    public int ClearFinishedJobs(string? overrideQueuePath = null)
    {
        var jobs = LoadQueue(overrideQueuePath);
        int removed = jobs.RemoveAll(j => j.Status is "DONE" or "FAILED" or "STOPPED");
        if (removed > 0)
        {
            SaveQueue(jobs, overrideQueuePath);
            StateChanged?.Invoke();
        }
        return removed;
    }

    public void StopActiveRun()
    {
        try { _runCts?.Cancel(); } catch { }
    }

    // ==================== PURE PARSING & PROMPT HELPERS ====================

    public static bool IsGitAvailable()
    {
        try
        {
            var (rc, _, _) = RunProcessSync("git", ["--version"], Environment.CurrentDirectory, 5000);
            return rc == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Synchronous, SynchronizationContext-free process runner safe to call from any thread
    /// (including WPF UI thread) without risk of async deadlock.
    /// </summary>
    public static (int ExitCode, string Stdout, string Stderr) RunProcessSync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDir,
        int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить процесс: {fileName}");
        try { proc.StandardInput.Close(); } catch { }

        Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> errTask = proc.StandardError.ReadToEndAsync();

        if (!proc.WaitForExit(Math.Max(1000, timeoutMs)))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-9, "", $"[timeout after {timeoutMs}ms]");
        }

        string stdout = outTask.Wait(2000) ? outTask.Result : "";
        string stderr = errTask.Wait(2000) ? errTask.Result : "";
        return (proc.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// Ensures the target workspace folder exists, is an initialized git repository, has local git
    /// user identity if none is configured globally, and has an initial HEAD commit so git worktree
    /// and git diff work immediately. Never overwrites existing user files.
    /// </summary>
    public static bool EnsureGitRepositoryInitialized(string folderPath, string template = "auto", string? goalHint = null)
    {
        Directory.CreateDirectory(folderPath);
        bool initializedNow = false;

        bool hasGit = Directory.Exists(Path.Combine(folderPath, ".git")) || File.Exists(Path.Combine(folderPath, ".git"));
        if (!hasGit)
        {
            RunProcessSync("git", ["init", "-b", "main"], folderPath, 30000);
            initializedNow = true;
        }

        // Ensure git user.name / user.email exist (so commits never fail on fresh Windows PCs)
        var (nameRc, nameOut, _) = RunProcessSync("git", ["config", "user.name"], folderPath, 15000);
        if (nameRc != 0 || string.IsNullOrWhiteSpace(nameOut))
            RunProcessSync("git", ["config", "user.name", "Brazhnichenko Hub"], folderPath, 15000);
        var (mailRc, mailOut, _) = RunProcessSync("git", ["config", "user.email"], folderPath, 15000);
        if (mailRc != 0 || string.IsNullOrWhiteSpace(mailOut))
            RunProcessSync("git", ["config", "user.email", "ralph@local"], folderPath, 15000);

        // Check if HEAD already exists
        var (headRc, _, _) = RunProcessSync("git", ["rev-parse", "--verify", "HEAD"], folderPath, 15000);
        if (headRc == 0)
            return initializedNow;

        bool isEmptyWorkspace = !Directory.EnumerateFileSystemEntries(folderPath)
            .Any(e => !Path.GetFileName(e).Equals(".git", StringComparison.OrdinalIgnoreCase));

        string resolvedTpl = (template ?? "auto").Trim().ToLowerInvariant();
        if (resolvedTpl == "auto")
        {
            string hint = (goalHint ?? "").ToLowerInvariant();
            if (hint.Contains("python") || hint.Contains("pytest") || hint.Contains("fastapi") || hint.Contains("flask"))
                resolvedTpl = "python";
            else if (hint.Contains("c#") || hint.Contains("dotnet") || hint.Contains(".net") || hint.Contains("xunit") || hint.Contains("asp.net") || hint.Contains("blazor"))
                resolvedTpl = "dotnet";
            else
                resolvedTpl = "js";
        }

        if (isEmptyWorkspace)
        {
            string gitignorePath = Path.Combine(folderPath, ".gitignore");
            if (!File.Exists(gitignorePath))
                File.WriteAllText(gitignorePath, "node_modules/\n__pycache__/\n.venv/\nbin/\nobj/\ndist/\n", Encoding.UTF8);

            if (resolvedTpl == "js")
            {
                Directory.CreateDirectory(Path.Combine(folderPath, "src"));
                Directory.CreateDirectory(Path.Combine(folderPath, "tests"));
                string pkgName = Slugify(Path.GetFileName(folderPath));
                File.WriteAllText(
                    Path.Combine(folderPath, "package.json"),
                    $$"""
                    {
                      "name": "{{pkgName}}",
                      "version": "1.0.0",
                      "type": "module",
                      "scripts": {
                        "test": "node --test"
                      }
                    }
                    """ + "\n",
                    Encoding.UTF8);
                File.WriteAllText(
                    Path.Combine(folderPath, "AGENTS.md"),
                    """
                    # AGENTS.md
                    - Pure HTML5/CSS/JS (ES Modules, `"type": "module"`), zero external npm dependencies.
                    - Place core logic/physics/state in pure testable ES modules under `src/` (no DOM dependency) so automated tests verify them cleanly.
                    - Write all automated tests under `tests/` using Node's built-in `node:test` and `node:assert/strict` (`node --test`).
                    """ + "\n",
                    Encoding.UTF8);
                File.WriteAllText(
                    Path.Combine(folderPath, "tests", "smoke.test.js"),
                    """
                    import test from 'node:test';
                    import assert from 'node:assert/strict';

                    test('workspace ready', () => {
                      assert.equal(true, true);
                    });
                    """ + "\n",
                    Encoding.UTF8);
            }
            else if (resolvedTpl == "dotnet")
            {
                string projName = ToPascalIdentifier(Path.GetFileName(folderPath), "AppCore");
                string testProjName = $"{projName}.Tests";
                string tfm = DetectInstalledDotnetTfm();
                string srcProjDir = Path.Combine(folderPath, "src", projName);
                string testProjDir = Path.Combine(folderPath, "tests", testProjName);
                Directory.CreateDirectory(srcProjDir);
                Directory.CreateDirectory(testProjDir);

                File.WriteAllText(
                    Path.Combine(srcProjDir, $"{projName}.csproj"),
                    $$"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>{{tfm}}</TargetFramework>
                        <Nullable>enable</Nullable>
                        <ImplicitUsings>enable</ImplicitUsings>
                      </PropertyGroup>
                    </Project>
                    """ + "\n",
                    Encoding.UTF8);

                File.WriteAllText(
                    Path.Combine(srcProjDir, "AppInfo.cs"),
                    $$"""
                    namespace {{projName}};

                    public static class AppInfo
                    {
                        public const string Name = "{{projName}}";
                    }
                    """ + "\n",
                    Encoding.UTF8);

                File.WriteAllText(
                    Path.Combine(testProjDir, $"{testProjName}.csproj"),
                    $$"""
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>{{tfm}}</TargetFramework>
                        <Nullable>enable</Nullable>
                        <ImplicitUsings>enable</ImplicitUsings>
                        <IsPackable>false</IsPackable>
                        <IsTestProject>true</IsTestProject>
                      </PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.13.0" />
                        <PackageReference Include="xunit" Version="2.9.3" />
                        <PackageReference Include="xunit.runner.visualstudio" Version="3.0.2">
                          <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                          <PrivateAssets>all</PrivateAssets>
                        </PackageReference>
                      </ItemGroup>
                      <ItemGroup>
                        <ProjectReference Include="..\..\src\{{projName}}\{{projName}}.csproj" />
                      </ItemGroup>
                    </Project>
                    """ + "\n",
                    Encoding.UTF8);

                File.WriteAllText(
                    Path.Combine(testProjDir, "SmokeTests.cs"),
                    $$"""
                    using {{projName}};
                    using Xunit;

                    namespace {{testProjName}};

                    public sealed class SmokeTests
                    {
                        [Fact]
                        public void Workspace_IsReady()
                        {
                            Assert.Equal("{{projName}}", AppInfo.Name);
                        }
                    }
                    """ + "\n",
                    Encoding.UTF8);

                string srcGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();
                string testGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();
                File.WriteAllText(
                    Path.Combine(folderPath, $"{projName}.sln"),
                    $$"""
                    Microsoft Visual Studio Solution File, Format Version 12.00
                    # Visual Studio Version 17
                    Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "{{projName}}", "src\{{projName}}\{{projName}}.csproj", "{{srcGuid}}"
                    EndProject
                    Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "{{testProjName}}", "tests\{{testProjName}}\{{testProjName}}.csproj", "{{testGuid}}"
                    EndProject
                    Global
                    	GlobalSection(SolutionConfigurationPlatforms) = preSolution
                    		Debug|Any CPU = Debug|Any CPU
                    		Release|Any CPU = Release|Any CPU
                    	EndGlobalSection
                    	GlobalSection(ProjectConfigurationPlatforms) = postSolution
                    		{{srcGuid}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                    		{{srcGuid}}.Debug|Any CPU.Build.0 = Debug|Any CPU
                    		{{srcGuid}}.Release|Any CPU.ActiveCfg = Release|Any CPU
                    		{{srcGuid}}.Release|Any CPU.Build.0 = Release|Any CPU
                    		{{testGuid}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                    		{{testGuid}}.Debug|Any CPU.Build.0 = Debug|Any CPU
                    		{{testGuid}}.Release|Any CPU.ActiveCfg = Release|Any CPU
                    		{{testGuid}}.Release|Any CPU.Build.0 = Release|Any CPU
                    	EndGlobalSection
                    EndGlobal
                    """ + "\n",
                    Encoding.UTF8);

                File.WriteAllText(
                    Path.Combine(folderPath, "AGENTS.md"),
                    $$"""
                    # AGENTS.md
                    - Modern C# / .NET (`{{tfm}}`, nullable enabled, implicit usings).
                    - Place production code in `src/{{projName}}/` and xUnit tests in `tests/{{testProjName}}/`.
                    - Run `dotnet test --verbosity minimal` to verify every change.
                    """ + "\n",
                    Encoding.UTF8);
            }
            else if (resolvedTpl == "python")
            {
                Directory.CreateDirectory(Path.Combine(folderPath, "src"));
                Directory.CreateDirectory(Path.Combine(folderPath, "tests"));
                File.WriteAllText(
                    Path.Combine(folderPath, "AGENTS.md"),
                    """
                    # AGENTS.md
                    - Clean Python 3 with minimal dependencies.
                    - Place core modules under `src/` and unit tests under `tests/` (`pytest -q`).
                    """ + "\n",
                    Encoding.UTF8);
                File.WriteAllText(
                    Path.Combine(folderPath, "tests", "test_smoke.py"),
                    "def test_workspace_ready():\n    assert True\n",
                    Encoding.UTF8);
            }
            else
            {
                File.WriteAllText(
                    Path.Combine(folderPath, "README.md"),
                    $"# {Path.GetFileName(folderPath)}\n",
                    Encoding.UTF8);
            }
        }

        // Create initial HEAD commit so git worktree and git diff work immediately
        RunProcessSync("git", ["add", "-A"], folderPath, 30000);
        var (cRc, _, _) = RunProcessSync("git", ["commit", "-m", "chore: initial commit"], folderPath, 30000);
        if (cRc != 0)
            RunProcessSync("git", ["commit", "--allow-empty", "-m", "chore: initial commit"], folderPath, 30000);

        return true;
    }

    public static string ToPascalIdentifier(string? raw, string fallback = "AppCore")
    {
        var parts = Regex.Split(raw ?? "", @"[^A-Za-z0-9]+")
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : ""));
        string joined = string.Concat(parts);
        if (string.IsNullOrEmpty(joined) || char.IsDigit(joined[0]))
            return fallback;
        return joined.Length > 40 ? joined[..40] : joined;
    }

    public static string DetectInstalledDotnetTfm()
    {
        try
        {
            var (rc, stdout, _) = RunProcessSync("dotnet", ["--list-sdks"], Environment.CurrentDirectory, 10000);
            if (rc == 0)
            {
                int bestMajor = 0;
                foreach (string line in stdout.Replace("\r\n", "\n").Split('\n'))
                {
                    var m = Regex.Match(line.Trim(), @"^(\d+)\.");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out int maj) && maj >= 8 && maj > bestMajor)
                        bestMajor = maj;
                }
                if (bestMajor >= 8)
                    return $"net{bestMajor}.0";
            }
        }
        catch { }
        return "net9.0";
    }

    public static string UtcNow() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public static string Slugify(string text)
    {
        string s = Regex.Replace((text ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
        if (s.Length > 48) s = s[..48].TrimEnd('-');
        return string.IsNullOrEmpty(s) ? "feature" : s;
    }

    public static List<RalphTaskItem> ParseTasksMarkdown(string text)
    {
        var list = new List<RalphTaskItem>();
        int autoIdx = 1;
        string[] lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = TaskLineRegex.Match(lines[i]);
            if (!m.Success) continue;
            bool done = m.Groups[2].Value.Equals("x", StringComparison.OrdinalIgnoreCase);
            string tid = m.Groups[3].Success && !string.IsNullOrWhiteSpace(m.Groups[3].Value)
                ? m.Groups[3].Value.Trim()
                : $"T{autoIdx}";
            string title = m.Groups[4].Value.Trim();
            list.Add(new RalphTaskItem(tid, title, done, i));
            autoIdx++;
        }
        return list;
    }

    public static bool MarkTaskDone(string tasksFilePath, string taskId)
    {
        if (!File.Exists(tasksFilePath)) return false;
        string[] lines = File.ReadAllText(tasksFilePath, Encoding.UTF8).Replace("\r\n", "\n").Split('\n');
        var items = ParseTasksMarkdown(string.Join("\n", lines));
        foreach (var item in items)
        {
            if (item.TaskId.Equals(taskId, StringComparison.OrdinalIgnoreCase))
            {
                lines[item.LineIndex] = Regex.Replace(lines[item.LineIndex], @"\[ \]", "[x]");
                File.WriteAllText(tasksFilePath, string.Join("\n", lines).TrimEnd() + "\n", Encoding.UTF8);
                return true;
            }
        }
        return false;
    }

    public static void AppendTask(string tasksFilePath, string taskId, string title)
    {
        string? dir = Path.GetDirectoryName(tasksFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string existing = File.Exists(tasksFilePath)
            ? File.ReadAllText(tasksFilePath, Encoding.UTF8).TrimEnd()
            : "# TASKS";
        string clean = Regex.Replace(title ?? "", @"\s+", " ").Trim();
        File.WriteAllText(tasksFilePath, $"{existing}\n- [ ] {taskId}: {clean}\n", Encoding.UTF8);
    }

    public static void AppendProgress(string progressFilePath, string heading, IEnumerable<string> bullets)
    {
        string? dir = Path.GetDirectoryName(progressFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string existing = File.Exists(progressFilePath)
            ? File.ReadAllText(progressFilePath, Encoding.UTF8).TrimEnd()
            : "# PROGRESS";
        var sb = new StringBuilder(existing);
        sb.Append("\n\n## ").Append(heading).Append('\n');
        foreach (string b in bullets)
        {
            string t = b.Trim();
            if (!string.IsNullOrEmpty(t))
                sb.Append("- ").Append(t).Append('\n');
        }
        File.WriteAllText(progressFilePath, sb.ToString(), Encoding.UTF8);
    }

    public static int ResolveEffectiveStepTimeoutSec(int configuredTimeoutSec, string? modelIdOrFile)
    {
        int baseSec = configuredTimeoutSec > 0 ? configuredTimeoutSec : 480;
        // Older queued jobs defaulted to 240s, which is too tight for 50-70 tok/s offloaded tiers (Balanced / Ultra / GGUF)
        // on multi-file dev/review steps; ensure at least 480s so productive steps never get killed mid-write.
        bool isCompactFast = !string.IsNullOrWhiteSpace(modelIdOrFile)
            && modelIdOrFile.Contains("compact", StringComparison.OrdinalIgnoreCase);
        int floorSec = isCompactFast ? 300 : 480;
        return Math.Max(baseSec, floorSec);
    }

    public static bool HasExplicitReviewVerdict(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return VerdictLineRegex.IsMatch(text)
            || Regex.IsMatch(text, @"\b(APPROVED|CHANGES_REQUESTED)\b", RegexOptions.IgnoreCase);
    }

    public static string ParseReviewVerdict(string text)
    {
        var m = VerdictLineRegex.Match(text ?? "");
        if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        if (Regex.IsMatch(text ?? "", @"\bCHANGES_REQUESTED\b", RegexOptions.IgnoreCase)) return "CHANGES_REQUESTED";
        if (Regex.IsMatch(text ?? "", @"\bAPPROVED\b", RegexOptions.IgnoreCase)) return "APPROVED";
        return "CHANGES_REQUESTED";
    }

    public static string DetectTestCommand(string workDir)
    {
        string pkgPath = Path.Combine(workDir, "package.json");
        if (File.Exists(pkgPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkgPath, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("scripts", out var scripts)
                    && scripts.TryGetProperty("test", out var testEl)
                    && testEl.ValueKind == JsonValueKind.String
                    && !(testEl.GetString() ?? "").Contains("no test specified", StringComparison.OrdinalIgnoreCase))
                {
                    return "npm test";
                }
            }
            catch { }
            return "node --test";
        }
        if (Directory.EnumerateFiles(workDir, "*.slnx").Any()
            || Directory.EnumerateFiles(workDir, "*.sln").Any()
            || Directory.EnumerateFiles(workDir, "*.csproj").Any())
        {
            return "dotnet test --verbosity minimal";
        }
        if (File.Exists(Path.Combine(workDir, "pyproject.toml"))
            || File.Exists(Path.Combine(workDir, "pytest.ini"))
            || Directory.EnumerateFiles(workDir, "test_*.py").Any())
        {
            return "pytest -q";
        }
        return "node --test";
    }

    public static bool MatchesAnyGlob(string relPosixPath, IReadOnlyList<string> patterns)
    {
        string norm = relPosixPath.Replace('\\', '/').TrimStart('.', '/');
        string fileName = Path.GetFileName(norm);
        foreach (string rawPat in patterns)
        {
            string pat = rawPat.Replace('\\', '/').TrimStart('.', '/');
            if (pat.EndsWith('/'))
            {
                if (norm.StartsWith(pat, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (GlobMatch(norm, pat) || GlobMatch(fileName, pat))
            {
                return true;
            }
        }
        return false;
    }

    private static bool GlobMatch(string input, string pattern)
    {
        string regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase);
    }

    public static string? FindPiLauncherPath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return overridePath;
        string? env = Environment.GetEnvironmentVariable("RALPH_PI_LAUNCHER");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string standard = Path.Combine(home, ".pi", "agent", "bin", "pi-launcher.js");
        if (File.Exists(standard)) return standard;
        return null;
    }

    public static string BuildSharedKvPrefix(string workDir)
    {
        var parts = new List<string>
        {
            "# PROJECT CONTEXT (IMMUTABLE PREFIX)",
            "Follow repository conventions strictly. Keep solutions minimal, clean, well-tested, and deterministic."
        };
        string agents = ReadOptionalText(Path.Combine(workDir, "AGENTS.md"), 6000);
        if (!string.IsNullOrEmpty(agents))
            parts.Add("## AGENTS.md\n" + agents);
        string spec = ReadOptionalText(Path.Combine(workDir, ".pipeline", "SPEC.md"), 12000);
        if (!string.IsNullOrEmpty(spec))
            parts.Add("## .pipeline/SPEC.md\n" + spec);
        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Prepares `.pipeline/` once per new job so stale SPEC.md / TASKS.md / PROGRESS.md / REVIEW.md
    /// left in `main` from an earlier merged feature never shadow a new feature's tasks.
    /// Does nothing on subsequent resumes once `job.WorkspacePrepared` is true.
    /// </summary>
    public static bool PreparePipelineWorkspaceFiles(string pipeDir, RalphQueueJob job)
    {
        if (job.WorkspacePrepared)
            return false;

        Directory.CreateDirectory(pipeDir);

        // Always clear stale progress & review from any previous merged feature in main
        foreach (string stale in new[] { "PROGRESS.md", "REVIEW.md" })
        {
            string p = Path.Combine(pipeDir, stale);
            if (File.Exists(p)) File.Delete(p);
        }

        if (job.HybridFromSpec)
        {
            if (!string.IsNullOrWhiteSpace(job.ExternalSpecDir) && Directory.Exists(job.ExternalSpecDir))
            {
                foreach (string fn in new[] { "SPEC.md", "TASKS.md" })
                {
                    string src = Path.Combine(job.ExternalSpecDir, fn);
                    string dst = Path.Combine(pipeDir, fn);
                    if (File.Exists(src))
                        File.Copy(src, dst, overwrite: true);
                }
            }
        }
        else if (job.Stage == "stage1_pm")
        {
            // Clean slate for Stage 1 PM so old feature specs in main are replaced cleanly
            foreach (string stale in new[] { "SPEC.md", "TASKS.md" })
            {
                string p = Path.Combine(pipeDir, stale);
                if (File.Exists(p)) File.Delete(p);
            }
        }

        job.WorkspacePrepared = true;
        return true;
    }

    public static string BuildStage1PmPrompt(string workDir, string featureSlug, string goal, string repoTree)
    {
        string prefix = BuildSharedKvPrefix(workDir);
        return $$"""
            {{prefix}}

            # STAGE 1 — ARCHITECTURAL DECOMPOSITION (ROLE: PM / TECH LEAD)
            Feature slug: `{{featureSlug}}`
            You have READ + WRITE access ONLY for `.pipeline/SPEC.md` and `.pipeline/TASKS.md`.
            DO NOT modify any application source code or test files in Stage 1.

            ## Repository File Tree
            ```
            {{repoTree}}
            ```

            ## High-Level Task
            {{goal}}

            ## Required Deliverables
            1. Inspect relevant existing files with `read` as needed.
            2. Write `.pipeline/SPEC.md` containing:
               - Goal & scope
               - Public interfaces / contracts / file layout
               - Edge cases & invariants
               - Concrete acceptance criteria and exact test command
            3. Write `.pipeline/TASKS.md` containing 3 to 7 small, atomic, ordered TDD subtasks using EXACT checkbox format:
               - [ ] T1: <concise imperative task with target files and tests>
               - [ ] T2: <...>
               Every task must implement both its code slice AND unit tests so the test suite passes (exit 0) at the end of EVERY individual task (do not create standalone "write failing tests only" tasks).

            Write both files cleanly and finish with a short summary.
            """;
    }

    public static string BuildStage2DevPrompt(string workDir, string taskId, string taskTitle, string testCmd, string failureLog = "")
    {
        string prefix = BuildSharedKvPrefix(workDir);
        string progress = ReadOptionalText(Path.Combine(workDir, ".pipeline", "PROGRESS.md"), 6000);
        string progressBlock = string.IsNullOrEmpty(progress)
            ? ""
            : $"## .pipeline/PROGRESS.md (Facts from completed subtasks)\n{progress}\n\n";
        string retryBlock = string.IsNullOrEmpty(failureLog)
            ? ""
            : $"\n## PREVIOUS ATTEMPT FAILED — FIX THIS ERROR\nThe automated verifier `{testCmd}` failed with:\n```\n{TrimTail(failureLog, 3000)}\n```\nFix the root cause completely and re-run the tests.\n";

        return $$"""
            {{prefix}}

            {{progressBlock}}# STAGE 2 — TDD IMPLEMENTATION (ROLE: DEVELOPER)
            Current atomic task: **`{{taskId}}` — {{taskTitle}}**

            Rules:
            1. Implement ONLY `{{taskId}}` according to `.pipeline/SPEC.md`. Do not rewrite unrelated files.
            2. Write or update unit tests covering this task and its edge cases.
            3. Run the verification command via `bash`: `{{testCmd}}` and confirm exit code 0 before finishing.
            4. Do NOT edit `.pipeline/TASKS.md` or `.pipeline/PROGRESS.md` (the orchestrator updates them automatically after independent verification).
            {{retryBlock}}
            Finish with a concise 3-bullet summary of files changed and key technical facts discovered.
            """;
    }

    public static string BuildStage3QaPrompt(string workDir, string featureDiff, string testCmd, string allowedGlobs)
    {
        string prefix = BuildSharedKvPrefix(workDir);
        return $$"""
            {{prefix}}

            # STAGE 3 — SPEC-CONFORMANCE & INTEGRATION QA (ROLE: QA ENGINEER)
            You are an independent QA engineer with a fresh context.
            STRICT RULE: You may ONLY create or edit test files matching: `{{allowedGlobs}}`.
            DO NOT modify application/production code! Any edits outside test paths will be automatically reverted.

            ## Feature Diff Implemented So Far
            ```diff
            {{featureDiff}}
            ```

            ## Your Mission
            1. Audit the diff strictly against the public contracts, invariants, and acceptance criteria in `.pipeline/SPEC.md`.
            2. Add ONLY high-value missing integration tests (module interactions) or realistic edge-case tests explicitly implied by `.pipeline/SPEC.md`.
            3. DO NOT invent artificial fuzz/corruption tests (such as mutating internal/private fields to `NaN`, `Infinity`, or `undefined`) unless `.pipeline/SPEC.md` explicitly requires handling corrupted internal state.
            4. Verify every assertion in your new tests carefully so you do not introduce buggy tests.
            5. If `.pipeline/SPEC.md` is already well-covered by existing tests, DO NOT force unnecessary extra test files — simply run `{{testCmd}}` via `bash` and confirm it passes.
            6. If a valid spec-backed test exposes a real bug in production code, KEEP that failing test and clearly explain which `.pipeline/SPEC.md` requirement was violated.
            """;
    }

    /// <summary>
    /// Decides which stage follows a green Stage 2 Dev pass:
    /// - After initial T1..Tn implementation -> go to Stage 3 (QA).
    /// - After FIX-QA-* or FIX-REVIEW-* passes (where QA's tests are already committed and just passed exit 0)
    ///   -> skip redundant synthetic QA generation and proceed directly to Stage 4 (Independent Review).
    /// </summary>
    public static string DetermineNextStageAfterDev(IEnumerable<string> executedTaskIdsInThisPass)
    {
        bool wasFixPass = executedTaskIdsInThisPass.Any(id =>
            id.StartsWith("FIX-QA-", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("FIX-REVIEW-", StringComparison.OrdinalIgnoreCase));
        return wasFixPass ? "stage4_review" : "stage3_qa";
    }

    public static string BuildStage4ReviewPrompt(
        string workDir,
        string featureDiff,
        string? previousReviewText = null,
        bool conciseRetry = false)
    {
        string prefix = BuildSharedKvPrefix(workDir);
        string followUpBlock = "";
        if (!string.IsNullOrWhiteSpace(previousReviewText))
        {
            string trimmedPrev = previousReviewText.Length > 4500
                ? previousReviewText[..4500] + "\n... [truncated]"
                : previousReviewText;
            followUpBlock = $"""

                ## Follow-Up Re-Review Context (Previous `.pipeline/REVIEW.md`)
                This is a FOLLOW-UP re-review after `FIX-REVIEW` fixes were applied and all automated tests passed.
                Verify that the concrete findings below were resolved and check for regressions — DO NOT re-audit every untouched file from scratch!
                ```markdown
                {trimmedPrev}
                ```
                """;
        }
        string retryNote = conciseRetry
            ? "\n- IMPORTANT (RETRY AFTER TIMEOUT): Inspect at most 3–4 key files directly referenced in the diff, then IMMEDIATELY output your `STATUS: APPROVED` or `STATUS: CHANGES_REQUESTED` verdict without excessive file reads."
            : "";

        return $$"""
            {{prefix}}

            # STAGE 4 — INDEPENDENT CODE REVIEW (ROLE: PRINCIPAL REVIEWER — READ-ONLY)
            You are an independent reviewer with READ-ONLY access (`read` tool only). You have NOT seen the developer's chat history.{{followUpBlock}}

            ## Final Feature Diff
            ```diff
            {{featureDiff}}
            ```

            ## Audit Checklist
            1. Does the implementation satisfy every acceptance criterion in `.pipeline/SPEC.md`?
            2. Are there security issues, race conditions, null/boundary bugs, resource leaks, or dead code?
            3. Are tests meaningful and non-trivial?
            4. Does the code follow project conventions (`AGENTS.md` if present)?
            5. Be decisive and concise: only inspect files you genuinely need beyond the diff above.{{retryNote}}

            ## Required Output Format
            Start your final response with EXACTLY one status line:
            `STATUS: APPROVED`
            or
            `STATUS: CHANGES_REQUESTED`

            Followed by concise markdown sections:
            - `## Summary`
            - `## Findings` (only concrete, actionable issues with file paths; skip nitpicks if code is solid!)
            """;
    }

    // ==================== GIT OPERATIONS ====================

    public static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string workingDir,
        int timeoutSec = 120,
        CancellationToken ct = default,
        string? stdinText = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Не удалось запустить процесс: {fileName}");
        Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> errTask = proc.StandardError.ReadToEndAsync();

        try
        {
            if (stdinText is not null)
                await proc.StandardInput.WriteAsync(stdinText).ConfigureAwait(false);
            proc.StandardInput.Close();
        }
        catch { }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, timeoutSec)));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (proc.ExitCode, await outTask.ConfigureAwait(false), await errTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            string o = outTask.IsCompleted ? outTask.Result : "";
            string e = errTask.IsCompleted ? errTask.Result : "";
            if (ct.IsCancellationRequested) throw;
            return (-9, o, e + $"\n[timeout after {timeoutSec}s]");
        }
    }

    public static async Task<string> RunGitOrThrowAsync(string repoDir, params string[] args)
    {
        var (rc, stdout, stderr) = await RunProcessAsync("git", args, repoDir, timeoutSec: 60);
        if (rc != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({rc}): {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
        return stdout.Trim();
    }

    public static async Task<(string WorktreePath, string Branch, string BaseSha)> GitEnsureWorktreeAsync(
        string repoDir, string featureSlug, string? worktreeRootOverride = null)
    {
        string baseBranch = await RunGitOrThrowAsync(repoDir, "rev-parse", "--abbrev-ref", "HEAD");
        string baseSha = await RunGitOrThrowAsync(repoDir, "rev-parse", "HEAD");
        string branch = $"feat/{featureSlug}";

        string parent = Path.GetDirectoryName(Path.GetFullPath(repoDir)) ?? repoDir;
        string repoName = Path.GetFileName(Path.GetFullPath(repoDir));
        string wtRoot = worktreeRootOverride ?? Path.Combine(parent, $"{repoName}-worktrees");
        string wtPath = Path.Combine(wtRoot, featureSlug);

        if (Directory.Exists(wtPath) && (Directory.Exists(Path.Combine(wtPath, ".git")) || File.Exists(Path.Combine(wtPath, ".git"))))
            return (wtPath, branch, baseSha);

        Directory.CreateDirectory(wtRoot);
        var (refRc, _, _) = await RunProcessAsync("git", ["show-ref", "--verify", "--quiet", $"refs/heads/{branch}"], repoDir, 30);
        if (refRc == 0)
            await RunGitOrThrowAsync(repoDir, "worktree", "add", wtPath, branch);
        else
            await RunGitOrThrowAsync(repoDir, "worktree", "add", "-b", branch, wtPath, baseBranch);

        return (wtPath, branch, baseSha);
    }

    public static async Task<List<string>> GitChangedFilesAsync(string repoDir)
    {
        var (_, stdout, _) = await RunProcessAsync("git", ["status", "--porcelain", "-uall"], repoDir, 30);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in stdout.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length < 4) continue;
            string raw = line[3..].Trim();
            int arrow = raw.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0) raw = raw[(arrow + 4)..].Trim();
            raw = raw.Trim('"').Replace('\\', '/');
            if (!string.IsNullOrEmpty(raw)) files.Add(raw);
        }
        return files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<List<string>> GitEnforceAllowedPathsAsync(string repoDir, IReadOnlyList<string> allowedPatterns)
    {
        var effective = new List<string>(allowedPatterns) { ".pipeline/state.json" };
        var reverted = new List<string>();
        foreach (string rel in await GitChangedFilesAsync(repoDir))
        {
            if (MatchesAnyGlob(rel, effective)) continue;
            reverted.Add(rel);
            var (rc, _, _) = await RunProcessAsync("git", ["ls-files", "--error-unmatch", rel], repoDir, 20);
            if (rc == 0)
            {
                await RunProcessAsync("git", ["checkout", "HEAD", "--", rel], repoDir, 20);
            }
            else
            {
                string full = Path.Combine(repoDir, rel.Replace('/', Path.DirectorySeparatorChar));
                try { if (File.Exists(full)) File.Delete(full); } catch { }
            }
        }
        return reverted;
    }

    public static async Task<string?> GitCommitAllAsync(string repoDir, string message)
    {
        var changed = await GitChangedFilesAsync(repoDir);
        if (changed.Count == 0) return null;
        await RunGitOrThrowAsync(repoDir, "add", "-A");
        var (rc, stdout, stderr) = await RunProcessAsync("git", ["commit", "-m", message], repoDir, 30);
        if (rc != 0)
        {
            if ((stdout + stderr).Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
                return null;
            throw new InvalidOperationException($"git commit failed: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}");
        }
        return await RunGitOrThrowAsync(repoDir, "rev-parse", "HEAD");
    }

    public static async Task<string> GitDiffFromBaseAsync(string repoDir, string baseSha, int maxChars = 24000)
    {
        var (_, stdout, _) = await RunProcessAsync(
            "git", ["diff", $"{baseSha}..HEAD", "--", ".", ":(exclude).pipeline/state.json"], repoDir, 30);
        if (stdout.Length > maxChars)
            return stdout[..maxChars] + $"\n\n... [diff truncated at {maxChars} chars, total {stdout.Length} chars] ...\n";
        return stdout;
    }

    public static async Task<(bool Passed, string Output)> RunDeterministicTestGateAsync(
        string workDir, string testCmd, int timeoutSec = 120, CancellationToken ct = default)
    {
        string shell = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
        string[] args = OperatingSystem.IsWindows() ? ["/c", testCmd] : ["-c", testCmd];
        var (rc, stdout, stderr) = await RunProcessAsync(shell, args, workDir, timeoutSec, ct);
        string combined = (stdout + "\n" + stderr).Trim();
        return (rc == 0, combined);
    }

    public static async Task<PiRunResult> RunPiIsolatedAsync(
        string workDir,
        string prompt,
        string tools,
        string modelId,
        string thinkingLevel = "low",
        int timeoutSec = 240,
        string? piLauncherOverride = null,
        CancellationToken ct = default)
    {
        string? launcher = FindPiLauncherPath(piLauncherOverride);
        if (string.IsNullOrEmpty(launcher))
            throw new FileNotFoundException("CLI-агент `pi` не найден (~/.pi/agent/bin/pi-launcher.js). Установи: npm i -g @mariozechner/pi-coding-agent");

        var args = new List<string>
        {
            launcher,
            "-p",
            "--mode", "json",
            "--no-session",
            "--model", modelId,
            "--thinking", thinkingLevel,
            "--tools", tools,
            "--offline",
            "--no-mcp",
            "--no-extensions",
            "--no-skills",
            "--no-prompt-templates",
            "--no-context-files",
            "--no-themes"
        };

        // Pass prompt via UTF-8 stdin instead of CLI args to avoid Windows CreateProcess 32KB command-line limit
        // (essential for Stage 3 QA and Stage 4 Review prompts that include SPEC.md + large git diffs).
        var sw = Stopwatch.StartNew();
        var (rc, stdout, stderr) = await RunProcessAsync("node", args, workDir, timeoutSec, ct, stdinText: prompt);
        sw.Stop();

        var thinkSb = new StringBuilder();
        var textSb = new StringBuilder();
        int toolCalls = 0;
        int toolErrors = 0;
        var errors = new List<string>();

        foreach (string rawLine in stdout.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                string et = root.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
                if (et == "message_update" && root.TryGetProperty("assistantMessageEvent", out var ae))
                {
                    string aet = ae.TryGetProperty("type", out var atEl) ? atEl.GetString() ?? "" : "";
                    if (aet == "thinking_delta" && ae.TryGetProperty("delta", out var d1))
                        thinkSb.Append(d1.GetString());
                    else if (aet == "text_delta" && ae.TryGetProperty("delta", out var d2))
                        textSb.Append(d2.GetString());
                    else if (aet == "error" && ae.TryGetProperty("error", out var eEl))
                        errors.Add(eEl.ToString());
                }
                else if (et == "message_end" && root.TryGetProperty("message", out var msg))
                {
                    if (msg.TryGetProperty("errorMessage", out var em) && em.ValueKind == JsonValueKind.String)
                        errors.Add(em.GetString() ?? "");
                }
                else if (et == "tool_execution_start")
                {
                    toolCalls++;
                }
                else if (et == "tool_execution_end"
                    && root.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True)
                {
                    toolErrors++;
                }
            }
            catch { }
        }

        string reasoning = thinkSb.ToString();
        int hmmCount = HmmRegex.Matches(reasoning).Count;
        return new PiRunResult(
            ExitCode: rc,
            TimedOut: rc == -9,
            ElapsedSec: Math.Round(sw.Elapsed.TotalSeconds, 1),
            ToolCalls: toolCalls,
            ToolErrors: toolErrors,
            HmmCount: hmmCount,
            ReasoningChars: reasoning.Length,
            Answer: textSb.ToString(),
            Errors: errors.Take(5).ToList(),
            StderrTail: TrimTail(stderr, 500));
    }

    // ==================== FIFO QUEUE EXECUTION LOOP ====================

    public async Task StartQueueLoopAsync(
        Func<Action<string>, CancellationToken, Task>? ensureEngineReadyAsync = null,
        string? defaultModelId = null,
        int llmPort = 18080,
        string? overrideQueuePath = null)
    {
        if (!await _runGate.WaitAsync(0))
            return;

        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var jobs = LoadQueue(overrideQueuePath);
                var next = jobs.FirstOrDefault(j => j.Status == "QUEUED");
                if (next is null) break;

                ActiveJobId = next.Id;
                await RunSingleJobAsync(next.Id, ensureEngineReadyAsync, defaultModelId, llmPort, overrideQueuePath, ct);
            }
        }
        finally
        {
            ActiveJobId = null;
            _runGate.Release();
            StateChanged?.Invoke();
        }
    }

    private async Task RunSingleJobAsync(
        string jobId,
        Func<Action<string>, CancellationToken, Task>? ensureEngineReadyAsync,
        string? defaultModelId,
        int llmPort,
        string? overrideQueuePath,
        CancellationToken ct)
    {
        RalphQueueJob? Mutate(Action<RalphQueueJob> edit)
        {
            var list = LoadQueue(overrideQueuePath);
            var target = list.FirstOrDefault(x => x.Id == jobId);
            if (target is null) return null;
            edit(target);
            target.UpdatedAtUtc = UtcNow();
            SaveQueue(list, overrideQueuePath);
            StateChanged?.Invoke();
            return target;
        }

        var job = Mutate(j =>
        {
            j.Status = "RUNNING";
            j.Error = null;
        });
        if (job is null) return;

        void Log(string msg) => LogReceived?.Invoke($"[{DateTime.Now:HH:mm:ss}] [{job.FeatureSlug}] {msg}");

        try
        {
            // 1. Ensure local LLM engine is online
            bool engineOnline = await IsLocalEngineHealthyAsync(llmPort, ct);
            if (!engineOnline)
            {
                if (job.AutoStartEngine && ensureEngineReadyAsync is not null)
                {
                    Log("Движок остановлен — запускаю активную модель (Strata Compact / llama.cpp)…");
                    await ensureEngineReadyAsync(m => Log(m), ct);
                }
                else
                {
                    throw new InvalidOperationException($"Локальный движок на порту :{llmPort} не запущен. Запусти его в «Агенты и API» или включи автозапуск.");
                }
            }

            // 2. Ensure pi launcher exists & models.json has verified compat
            if (string.IsNullOrEmpty(FindPiLauncherPath()))
                throw new FileNotFoundException("`pi` не найден (~/.pi/agent/bin/pi-launcher.js). Установи: npm i -g @mariozechner/pi-coding-agent");

            string activeFile = !string.IsNullOrWhiteSpace(defaultModelId)
                ? defaultModelId
                : "Qwen4-35B-A3B-Compact.strata";
            string modelArg = string.IsNullOrWhiteSpace(job.ModelId)
                ? $"{AgentHarnessService.ServerKeyJson}/{Path.GetFileNameWithoutExtension(activeFile)}"
                : job.ModelId;
            AgentHarnessService.ConnectModelHarness("pi", llmPort, activeFile, Math.Max(HubConfig.Current.LlmCtxSize, 131072));

            // 3. Prepare worktree
            string workDir = job.WorktreePath;
            string branch = job.Branch;
            string baseSha = job.BaseSha;
            if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
            {
                if (job.UseWorktree)
                {
                    Log($"Создаю изолированный git worktree (ветка feat/{job.FeatureSlug})…");
                    (workDir, branch, baseSha) = await GitEnsureWorktreeAsync(job.RepoPath, job.FeatureSlug);
                }
                else
                {
                    workDir = job.RepoPath;
                    branch = await RunGitOrThrowAsync(workDir, "rev-parse", "--abbrev-ref", "HEAD");
                    baseSha = await RunGitOrThrowAsync(workDir, "rev-parse", "HEAD");
                }
                job = Mutate(j =>
                {
                    j.WorktreePath = workDir;
                    j.Branch = branch;
                    j.BaseSha = baseSha;
                })!;
            }

            string pipeDir = Path.Combine(workDir, ".pipeline");
            Directory.CreateDirectory(pipeDir);
            string specPath = Path.Combine(pipeDir, "SPEC.md");
            string tasksPath = Path.Combine(pipeDir, "TASKS.md");
            string progressPath = Path.Combine(pipeDir, "PROGRESS.md");
            string reviewPath = Path.Combine(pipeDir, "REVIEW.md");

            // Prepare .pipeline/ once for this job (clears stale files from previous features merged into main
            // and overwrites SPEC.md / TASKS.md with the new feature's external spec on Hybrid jobs).
            if (!job.WorkspacePrepared)
            {
                PreparePipelineWorkspaceFiles(pipeDir, job);
                job = Mutate(j => j.WorkspacePrepared = true)!;
                if (job.HybridFromSpec && !string.IsNullOrWhiteSpace(job.ExternalSpecDir))
                {
                    await GitCommitAllAsync(workDir, $"spec({job.FeatureSlug}): import external SPEC.md and TASKS.md");
                    Log("Импортировал новые SPEC.md и TASKS.md (старые артефакты предыдущей фичи очищены).");
                }
            }
            else if (job.Stage != "stage1_pm")
            {
                // Commit any user edits made during WAIT_APPROVAL pause
                string? userSha = await GitCommitAllAsync(workDir, $"spec({job.FeatureSlug}): approved SPEC.md and TASKS.md");
                if (userSha is not null)
                    Log($"Зафиксировал твои правки в SPEC/TASKS ({userSha[..8]}).");
            }

            int stepTimeoutSec = ResolveEffectiveStepTimeoutSec(job.TimeoutSec, job.ModelId);

            // ==================== STAGE 1: PM / TECH LEAD ====================
            if (job.Stage == "stage1_pm")
            {
                Log("STAGE 1 (PM/TechLead): генерирую .pipeline/SPEC.md и .pipeline/TASKS.md…");
                string tree = BuildRepoTree(workDir);
                string prompt = BuildStage1PmPrompt(workDir, job.FeatureSlug, job.Goal, tree);
                var res = await RunPiIsolatedAsync(workDir, prompt, "read,write", modelArg, job.ThinkingLevel, stepTimeoutSec, ct: ct);
                var reverted = await GitEnforceAllowedPathsAsync(workDir, Stage1AllowedGlobs);
                if (reverted.Count > 0)
                    Log($"[git-gate] Откатил лишние правки Stage 1: {string.Join(", ", reverted)}");

                Log($"Stage 1 завершён за {res.ElapsedSec}s (tools={res.ToolCalls}, hmm={res.HmmCount})");
                Mutate(j => j.History.Add(ToStepLog("stage1_pm", "spec+tasks", res)));

                if (!File.Exists(specPath) || !File.Exists(tasksPath))
                    throw new InvalidOperationException("Stage 1 не создал .pipeline/SPEC.md и .pipeline/TASKS.md.");

                var parsed = ParseTasksMarkdown(File.ReadAllText(tasksPath, Encoding.UTF8));
                if (parsed.Count == 0)
                    throw new InvalidOperationException("TASKS.md не содержит подзадач формата `- [ ] T1: ...`.");

                await GitCommitAllAsync(workDir, $"spec({job.FeatureSlug}): add SPEC.md and TASKS.md");
                await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);

                job = Mutate(j =>
                {
                    j.Stage = "stage2_dev";
                    j.TasksTotal = parsed.Count;
                    j.TasksCompleted = parsed.Count(t => t.Done);
                    if (j.PauseAfterStage1) j.Status = "WAIT_APPROVAL";
                })!;

                if (job.PauseAfterStage1)
                {
                    Log($"⏸ ПАУЗА (WAIT_APPROVAL): создано {parsed.Count} подзадач. Проверь SPEC.md / TASKS.md и нажми «Утвердить».");
                    return;
                }
            }

            // ==================== MAIN LOOP: STAGE 2 -> 3 -> 4 ====================
            while (!ct.IsCancellationRequested)
            {
                // -------------------- STAGE 2: DEVELOPER TDD --------------------
                if (job.Stage == "stage2_dev")
                {
                    var allTasks = ParseTasksMarkdown(File.ReadAllText(tasksPath, Encoding.UTF8));
                    var pending = allTasks.Where(t => !t.Done).ToList();
                    job = Mutate(j =>
                    {
                        j.TasksTotal = allTasks.Count;
                        j.TasksCompleted = allTasks.Count - pending.Count;
                    })!;

                    Log($"STAGE 2 (Developer TDD): осталось подзадач {pending.Count}/{allTasks.Count}.");
                    var executedIds = new List<string>();
                    foreach (var item in pending)
                    {
                        ct.ThrowIfCancellationRequested();
                        executedIds.Add(item.TaskId);
                        Mutate(j => j.CurrentSubtask = $"{item.TaskId}: {item.Title}");
                        Log($"→ {item.TaskId}: {item.Title}");

                        string failureLog = "";
                        bool passed = false;
                        PiRunResult? lastRes = null;

                        for (int attempt = 1; attempt <= job.MaxTaskRetries + 1; attempt++)
                        {
                            string prompt = BuildStage2DevPrompt(workDir, item.TaskId, item.Title, job.TestCommand, failureLog);
                            lastRes = await RunPiIsolatedAsync(workDir, prompt, "read,edit,write,bash", modelArg, job.ThinkingLevel, stepTimeoutSec, ct: ct);
                            var (ok, testOut) = await RunDeterministicTestGateAsync(workDir, job.TestCommand, 120, ct);
                            Log($"   Попытка {attempt}: {lastRes.ElapsedSec}s · tools={lastRes.ToolCalls} · hmm={lastRes.HmmCount} · tests={(ok ? "PASS" : "FAIL")}");
                            Mutate(j => j.History.Add(ToStepLog("stage2_dev", $"{item.TaskId}#try{attempt}", lastRes, testGate: ok)));
                            if (ok) { passed = true; break; }
                            failureLog = testOut;
                        }

                        if (!passed)
                        {
                            await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);
                            Mutate(j =>
                            {
                                j.Status = "NEEDS_HUMAN";
                                j.Error = $"Подзадача {item.TaskId} не прошла тесты `{j.TestCommand}` после {j.MaxTaskRetries + 1} попыток.";
                            });
                            Log($"⚠ NEEDS_HUMAN: {item.TaskId} не прошла тестовый гейт.");
                            return;
                        }

                        MarkTaskDone(tasksPath, item.TaskId);
                        var bullets = ExtractSummaryBullets(lastRes?.Answer ?? "", item.Title);
                        bullets.Add($"Проверено `{job.TestCommand}` (exit 0).");
                        AppendProgress(progressPath, $"{item.TaskId}: {item.Title}", bullets);
                        string? sha = await GitCommitAllAsync(workDir, $"feat({job.FeatureSlug}): {item.TaskId} {TrimHead(item.Title, 60)}");
                        Log($"   ✓ Коммит {item.TaskId} ({(sha is not null ? sha[..8] : "clean")})");

                        await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);
                        job = Mutate(j => j.TasksCompleted++)!;
                    }

                    string nextStage = DetermineNextStageAfterDev(executedIds);
                    job = Mutate(j =>
                    {
                        j.Stage = nextStage;
                        j.CurrentSubtask = nextStage == "stage4_review"
                            ? "QA-тесты зелёные → переход к независимому код-ревью"
                            : "QA: проверка контрактов SPEC.md";
                    })!;
                    if (nextStage == "stage4_review")
                        Log("✓ Все тесты (включая QA) зелёные — перехожу сразу в Stage 4 (Review) без повторного QA-цикла.");
                }

                // -------------------- STAGE 3: QA ENGINEER --------------------
                if (job.Stage == "stage3_qa")
                {
                    Log("STAGE 3 (QA Engineer): пишу граничные тесты (git-gate только tests/)…");
                    string diff = await GitDiffFromBaseAsync(workDir, job.BaseSha);
                    string prompt = BuildStage3QaPrompt(workDir, diff, job.TestCommand, string.Join(", ", DefaultTestGlobs));
                    var res = await RunPiIsolatedAsync(workDir, prompt, "read,edit,write,bash", modelArg, job.ThinkingLevel, stepTimeoutSec, ct: ct);
                    var reverted = await GitEnforceAllowedPathsAsync(workDir, DefaultTestGlobs);
                    if (reverted.Count > 0)
                        Log($"[git-gate] Откатил правки кода приложения на этапе QA: {string.Join(", ", reverted)}");

                    var (ok, testOut) = await RunDeterministicTestGateAsync(workDir, job.TestCommand, 120, ct);
                    Log($"Stage 3 завершён за {res.ElapsedSec}s · tools={res.ToolCalls} · hmm={res.HmmCount} · tests={(ok ? "PASS" : "BUG_FOUND")}");
                    Mutate(j => j.History.Add(ToStepLog("stage3_qa", $"qa#cycle{j.FixCycles}", res, testGate: ok)));
                    await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);

                    if (!ok)
                    {
                        if (job.FixCycles >= job.MaxFixCycles)
                        {
                            Mutate(j =>
                            {
                                j.Status = "NEEDS_HUMAN";
                                j.Error = $"QA-тесты всё ещё падают после лимита циклов ({j.MaxFixCycles}).";
                            });
                            Log($"⚠ NEEDS_HUMAN: достигнут лимит циклов исправления ({job.MaxFixCycles}).");
                            return;
                        }

                        int nextCycle = job.FixCycles + 1;
                        string fixId = $"FIX-QA-{nextCycle}";
                        await GitCommitAllAsync(workDir, $"test({job.FeatureSlug}): add failing QA tests ({fixId})");
                        string shortErr = TrimTail(testOut, 320).Replace('\n', ' ');
                        AppendTask(tasksPath, fixId, $"Fix bugs exposed by QA tests: {shortErr}");
                        job = Mutate(j =>
                        {
                            j.FixCycles = nextCycle;
                            j.Stage = "stage2_dev";
                            j.TasksTotal++;
                        })!;
                        Log($"↺ QA нашёл баг! Добавлена подзадача {fixId} → возврат в Stage 2 (цикл {nextCycle}/{job.MaxFixCycles}).");
                        continue;
                    }

                    await GitCommitAllAsync(workDir, $"test({job.FeatureSlug}): add QA edge-case tests");
                    job = Mutate(j =>
                    {
                        j.Stage = "stage4_review";
                        j.CurrentSubtask = "Независимое код-ревью (read-only)";
                    })!;
                }

                // -------------------- STAGE 4: REVIEWER (READ-ONLY) --------------------
                if (job.Stage == "stage4_review")
                {
                    Log($"STAGE 4 (Reviewer · read-only · таймаут {stepTimeoutSec}s): независимый аудит SPEC.md + git diff…");
                    string diff = await GitDiffFromBaseAsync(workDir, job.BaseSha);
                    string? prevReview = job.FixCycles > 0 && File.Exists(reviewPath)
                        ? File.ReadAllText(reviewPath)
                        : null;
                    string prompt = BuildStage4ReviewPrompt(workDir, diff, previousReviewText: prevReview, conciseRetry: false);
                    var res = await RunPiIsolatedAsync(workDir, prompt, "read", modelArg, job.ThinkingLevel, stepTimeoutSec, ct: ct);

                    if (res.TimedOut && !HasExplicitReviewVerdict(res.Answer))
                    {
                        Log($"⚠ Stage 4 таймаут ({res.ElapsedSec}s) без вердикта — делаю сфокусированный повторный проход…");
                        Mutate(j => j.History.Add(ToStepLog("stage4_review", $"review#cycle{j.FixCycles}#timeout", res, verdict: "TIMEOUT")));
                        string retryPrompt = BuildStage4ReviewPrompt(workDir, diff, previousReviewText: prevReview, conciseRetry: true);
                        res = await RunPiIsolatedAsync(workDir, retryPrompt, "read", modelArg, job.ThinkingLevel, stepTimeoutSec, ct: ct);
                    }

                    if (res.TimedOut && !HasExplicitReviewVerdict(res.Answer))
                    {
                        Mutate(j =>
                        {
                            j.Status = "FAILED";
                            j.Error = $"Stage 4 Review не уложился в таймаут ({stepTimeoutSec}s) без вердикта. Код и тесты уже зелёные — нажми «Продолжить» для повтора ревью.";
                            j.History.Add(ToStepLog("stage4_review", $"review#cycle{j.FixCycles}#timeout2", res, verdict: "TIMEOUT"));
                        });
                        await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);
                        Log($"⚠ Stage 4 снова упёрся в таймаут ({stepTimeoutSec}s) — REVIEW.md не перезаписан, задачу можно продолжить.");
                        return;
                    }

                    string reviewText = string.IsNullOrWhiteSpace(res.Answer)
                        ? "STATUS: CHANGES_REQUESTED\n\n## Findings\n- Empty reviewer response."
                        : res.Answer.Trim();
                    string verdict = ParseReviewVerdict(reviewText);
                    File.WriteAllText(reviewPath, reviewText + "\n", Encoding.UTF8);

                    Log($"Stage 4 завершён за {res.ElapsedSec}s · verdict={verdict}");
                    Mutate(j =>
                    {
                        j.ReviewVerdict = verdict;
                        j.History.Add(ToStepLog("stage4_review", $"review#cycle{j.FixCycles}", res, verdict: verdict));
                    });
                    await RefreshMetricsAsync(llmPort, jobId, overrideQueuePath, ct);

                    if (verdict == "APPROVED")
                    {
                        await GitCommitAllAsync(workDir, $"docs({job.FeatureSlug}): add APPROVED REVIEW.md");
                        Mutate(j =>
                        {
                            j.Stage = "done";
                            j.Status = "DONE";
                            j.CurrentSubtask = "Готово к мержу (APPROVED)";
                        });
                        Log($"✅ APPROVED! Ветка {job.Branch} готова к мержу.");
                        return;
                    }

                    if (job.FixCycles >= job.MaxFixCycles)
                    {
                        await GitCommitAllAsync(workDir, $"docs({job.FeatureSlug}): add REVIEW.md (NEEDS_HUMAN)");
                        Mutate(j =>
                        {
                            j.Status = "NEEDS_HUMAN";
                            j.Error = $"Ревьюер запросил правки после лимита циклов ({job.MaxFixCycles}). См. .pipeline/REVIEW.md.";
                        });
                        Log($"⚠ NEEDS_HUMAN: ревьюер запросил правки после {job.MaxFixCycles} циклов.");
                        return;
                    }

                    int nextCycle = job.FixCycles + 1;
                    string fixId = $"FIX-REVIEW-{nextCycle}";
                    await GitCommitAllAsync(workDir, $"docs({job.FeatureSlug}): add REVIEW.md ({fixId})");
                    AppendTask(tasksPath, fixId, "Address all actionable findings in .pipeline/REVIEW.md");
                    job = Mutate(j =>
                    {
                        j.FixCycles = nextCycle;
                        j.Stage = "stage2_dev";
                        j.TasksTotal++;
                    })!;
                    Log($"↺ Ревьюер запросил правки → добавлена {fixId}, возврат в Stage 2 (цикл {nextCycle}/{job.MaxFixCycles}).");
                    continue;
                }

                break;
            }
        }
        catch (OperationCanceledException)
        {
            Mutate(j =>
            {
                j.Status = "STOPPED";
                j.CurrentSubtask = "Остановлено пользователем";
            });
            Log("■ Конвейер остановлен пользователем.");
        }
        catch (Exception ex)
        {
            Mutate(j =>
            {
                j.Status = "FAILED";
                j.Error = ex.Message;
            });
            Log($"❌ Ошибка: {ex.Message}");
        }
    }

    private static async Task<bool> IsLocalEngineHealthyAsync(int port, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var resp = await http.GetAsync($"http://127.0.0.1:{port}/health", ct);
            if (!resp.IsSuccessStatusCode) return false;
            string body = await resp.Content.ReadAsStringAsync(ct);
            return body.Contains("\"loaded\":true", StringComparison.OrdinalIgnoreCase)
                || body.Contains("\"loaded\": true", StringComparison.OrdinalIgnoreCase)
                || body.Contains("\"status\":\"ok\"", StringComparison.OrdinalIgnoreCase)
                || body.Contains("\"status\": \"ok\"", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task RefreshMetricsAsync(int port, string jobId, string? overrideQueuePath, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            string json = await http.GetStringAsync($"http://127.0.0.1:{port}/metrics", ct);
            var snap = InferenceTelemetryService.ParseStrataMetricsJson(json);
            if (snap is null || !snap.Online) return;
            var list = LoadQueue(overrideQueuePath);
            var target = list.FirstOrDefault(x => x.Id == jobId);
            if (target is null) return;
            double tokS = snap.MeanTokPerSec > 0 ? snap.MeanTokPerSec : snap.LiveTokPerSec;
            target.LastDecodeTokS = Math.Round(tokS, 1);
            target.LastKvReusePct = Math.Round(snap.KvReusePercent ?? 0, 1);
            target.LastMtpAcceptPct = snap.DraftAcceptPercent.HasValue ? Math.Round(snap.DraftAcceptPercent.Value, 1) : null;
            SaveQueue(list, overrideQueuePath);
        }
        catch { }
    }

    private static RalphStepLog ToStepLog(string stage, string label, PiRunResult r, bool? testGate = null, string? verdict = null) =>
        new()
        {
            TimestampUtc = UtcNow(),
            Stage = stage,
            Label = label,
            ElapsedSec = r.ElapsedSec,
            ExitCode = r.ExitCode,
            ToolCalls = r.ToolCalls,
            ToolErrors = r.ToolErrors,
            HmmCount = r.HmmCount,
            ReasoningChars = r.ReasoningChars,
            TestGatePassed = testGate,
            Verdict = verdict
        };

    private static List<string> ExtractSummaryBullets(string answer, string fallback)
    {
        var bullets = new List<string>();
        foreach (string line in (answer ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string s = line.Trim();
            if (s.StartsWith("- ") || s.StartsWith("* ") || s.StartsWith("• "))
                bullets.Add(s[2..].Trim());
            if (bullets.Count >= 5) break;
        }
        if (bullets.Count == 0)
        {
            string flat = Regex.Replace(answer ?? "", @"\s+", " ").Trim();
            bullets.Add(string.IsNullOrEmpty(flat) ? fallback : TrimHead(flat, 240));
        }
        return bullets;
    }

    private static string BuildRepoTree(string root, int maxEntries = 100)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".git", "node_modules", "bin", "obj", "__pycache__", ".venv", "dist", ".worktrees" };
        var lines = new List<string>();

        void Walk(string dir, string relPrefix)
        {
            if (lines.Count >= maxEntries) return;
            foreach (string sub in Directory.EnumerateDirectories(dir).OrderBy(x => x))
            {
                string name = Path.GetFileName(sub);
                if (skip.Contains(name)) continue;
                string rel = string.IsNullOrEmpty(relPrefix) ? name : $"{relPrefix}/{name}";
                lines.Add(rel + "/");
                if (lines.Count >= maxEntries) return;
                Walk(sub, rel);
            }
            foreach (string f in Directory.EnumerateFiles(dir).OrderBy(x => x))
            {
                string name = Path.GetFileName(f);
                string rel = string.IsNullOrEmpty(relPrefix) ? name : $"{relPrefix}/{name}";
                lines.Add(rel);
                if (lines.Count >= maxEntries) return;
            }
        }

        try { Walk(root, ""); } catch { }
        return lines.Count > 0 ? string.Join("\n", lines) : "(empty repo)";
    }

    private static string ReadOptionalText(string path, int maxChars)
    {
        if (!File.Exists(path)) return "";
        try
        {
            string t = File.ReadAllText(path, Encoding.UTF8).Trim();
            return t.Length > maxChars ? t[..maxChars] + "\n... [truncated]" : t;
        }
        catch { return ""; }
    }

    private static string TrimHead(string s, int max) => s.Length <= max ? s : s[..max];
    private static string TrimTail(string s, int max) => s.Length <= max ? s : s[^max..];
}
