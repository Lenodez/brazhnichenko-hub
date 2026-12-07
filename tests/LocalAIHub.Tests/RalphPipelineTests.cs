using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class RalphPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public RalphPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ralph-hub-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void TaskParser_Progress_AndReviewVerdict_WorkAccurately()
    {
        string md = """
            # TASKS
            - [ ] T1: Create rate limiter module
            - [x] T2: Add smoke tests
            - [ ] Unnumbered subtask
            """;

        var items = RalphPipelineService.ParseTasksMarkdown(md);
        Assert.Equal(3, items.Count);
        Assert.Equal(("T1", false), (items[0].TaskId, items[0].Done));
        Assert.Equal(("T2", true), (items[1].TaskId, items[1].Done));
        Assert.Equal(("T3", false), (items[2].TaskId, items[2].Done));

        string tasksPath = Path.Combine(_tempDir, "TASKS.md");
        File.WriteAllText(tasksPath, md);
        Assert.True(RalphPipelineService.MarkTaskDone(tasksPath, "T1"));
        var after = RalphPipelineService.ParseTasksMarkdown(File.ReadAllText(tasksPath));
        Assert.True(after[0].Done);

        RalphPipelineService.AppendTask(tasksPath, "FIX-QA-1", "Handle zero refill rate");
        var afterAppend = RalphPipelineService.ParseTasksMarkdown(File.ReadAllText(tasksPath));
        Assert.Equal("FIX-QA-1", afterAppend[^1].TaskId);
        Assert.False(afterAppend[^1].Done);

        string progressPath = Path.Combine(_tempDir, "PROGRESS.md");
        RalphPipelineService.AppendProgress(progressPath, "T1: Rate limiter", ["Added src/rl.js", "Tests exit 0"]);
        Assert.Contains("## T1: Rate limiter", File.ReadAllText(progressPath));

        Assert.Equal("APPROVED", RalphPipelineService.ParseReviewVerdict("STATUS: APPROVED\n\nLooks clean."));
        Assert.Equal("CHANGES_REQUESTED", RalphPipelineService.ParseReviewVerdict("**STATUS:** CHANGES_REQUESTED\n- fix bug"));
        Assert.Equal("CHANGES_REQUESTED", RalphPipelineService.ParseReviewVerdict("Ambiguous text"));
        Assert.Equal("my-cool-feature", RalphPipelineService.Slugify("  My Cool Feature!! "));
    }

    [Fact]
    public void QueuePersistence_FullAndHybridInlineSpec_OrderAndApproveWork()
    {
        string repo = Path.Combine(_tempDir, "fake-repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        string queuePath = Path.Combine(_tempDir, "queue.json");

        // 1. Full mode job
        var j1 = RalphPipelineService.EnqueueJob(
            repoPath: repo,
            featureSlug: "auth-flow",
            goal: "Implement JWT refresh token rotation",
            pauseAfterStage1: true,
            testCommand: "dotnet test",
            overrideQueuePath: queuePath);
        Assert.Equal("stage1_pm", j1.Stage);
        Assert.Equal("QUEUED", j1.Status);
        Assert.False(j1.HybridFromSpec);

        // 2. Hybrid mode job with inline SPEC.md + TASKS.md (MCP style)
        var j2 = RalphPipelineService.EnqueueJob(
            repoPath: repo,
            featureSlug: "rate-limiter",
            goal: "",
            inlineSpecMarkdown: "# SPEC\nTokenBucket",
            inlineTasksMarkdown: "- [ ] T1: Implement TokenBucket + tests",
            testCommand: "node --test",
            overrideQueuePath: queuePath);
        Assert.Equal("stage2_dev", j2.Stage);
        Assert.True(j2.HybridFromSpec);
        Assert.False(string.IsNullOrWhiteSpace(j2.ExternalSpecDir));
        Assert.True(File.Exists(Path.Combine(j2.ExternalSpecDir!, "SPEC.md")));
        Assert.True(File.Exists(Path.Combine(j2.ExternalSpecDir!, "TASKS.md")));

        var svc = new RalphPipelineService();
        Assert.True(svc.MoveJobUp(j2.Id, queuePath));
        var loaded = RalphPipelineService.LoadQueue(queuePath);
        Assert.Equal(j2.Id, loaded[0].Id);

        // Simulate WAIT_APPROVAL -> ApproveOrResumeJob
        loaded[1].Status = "WAIT_APPROVAL";
        loaded[1].Stage = "stage2_dev";
        RalphPipelineService.SaveQueue(loaded, queuePath);
        Assert.True(svc.ApproveOrResumeJob(j1.Id, overrideQueuePath: queuePath));
        var reloaded = RalphPipelineService.LoadQueue(queuePath);
        Assert.Equal("QUEUED", reloaded.Single(x => x.Id == j1.Id).Status);

        // Cleanup staged spec dir created inside HubConfig.ConfigDir
        try { Directory.Delete(j2.ExternalSpecDir!, recursive: true); } catch { }
    }

    [Fact]
    public async Task GitWorktree_AndQaAllowedPathsGate_RevertsDisallowedEditsAndPreservesState()
    {
        string repo = Path.Combine(_tempDir, "git-demo");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        await RalphPipelineService.RunGitOrThrowAsync(repo, "init", "-b", "main");
        await RalphPipelineService.RunGitOrThrowAsync(repo, "config", "user.email", "test@local");
        await RalphPipelineService.RunGitOrThrowAsync(repo, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(repo, "src", "app.js"), "export const v = 1;\n");
        await RalphPipelineService.GitCommitAllAsync(repo, "init");

        var (wt, branch, baseSha) = await RalphPipelineService.GitEnsureWorktreeAsync(repo, "qa-gate-test");
        Assert.True(Directory.Exists(wt));
        Assert.Equal("feat/qa-gate-test", branch);

        // Simulate QA modifying allowed test file + orchestrator state.json + disallowed src/app.js + untracked hack.js
        Directory.CreateDirectory(Path.Combine(wt, "tests"));
        Directory.CreateDirectory(Path.Combine(wt, ".pipeline"));
        File.WriteAllText(Path.Combine(wt, "tests", "app.test.js"), "// ok\n");
        File.WriteAllText(Path.Combine(wt, ".pipeline", "state.json"), "{}\n");
        File.WriteAllText(Path.Combine(wt, "src", "app.js"), "export const v = 999;\n");
        File.WriteAllText(Path.Combine(wt, "hack.js"), "bad\n");

        var reverted = await RalphPipelineService.GitEnforceAllowedPathsAsync(wt, RalphPipelineService.DefaultTestGlobs);
        Assert.Contains("src/app.js", reverted);
        Assert.Contains("hack.js", reverted);
        Assert.DoesNotContain("tests/app.test.js", reverted);
        Assert.DoesNotContain(".pipeline/state.json", reverted);
        Assert.Equal("export const v = 1;", File.ReadAllText(Path.Combine(wt, "src", "app.js")).Trim());
        Assert.False(File.Exists(Path.Combine(wt, "hack.js")));
        Assert.True(File.Exists(Path.Combine(wt, "tests", "app.test.js")));
        Assert.True(File.Exists(Path.Combine(wt, ".pipeline", "state.json")));

        string? sha = await RalphPipelineService.GitCommitAllAsync(wt, "test: add qa test");
        Assert.NotNull(sha);
        string diff = await RalphPipelineService.GitDiffFromBaseAsync(wt, baseSha);
        Assert.Contains("tests/app.test.js", diff);
    }

    [Fact]
    public void SharedKvPrefix_IsIdenticalAcrossStages_AndTestCmdAutoDetects()
    {
        File.WriteAllText(Path.Combine(_tempDir, "AGENTS.md"), "Zero external deps.");
        Directory.CreateDirectory(Path.Combine(_tempDir, ".pipeline"));
        File.WriteAllText(Path.Combine(_tempDir, ".pipeline", "SPEC.md"), "# Spec\nFeature X");
        File.WriteAllText(Path.Combine(_tempDir, "package.json"), """{"scripts":{"test":"node --test"}}""");

        string prefix = RalphPipelineService.BuildSharedKvPrefix(_tempDir);
        string p2 = RalphPipelineService.BuildStage2DevPrompt(_tempDir, "T1", "Implement X", "npm test");
        string p3 = RalphPipelineService.BuildStage3QaPrompt(_tempDir, "+code", "npm test", "tests/");
        string p4 = RalphPipelineService.BuildStage4ReviewPrompt(_tempDir, "+code");

        Assert.StartsWith(prefix, p2);
        Assert.StartsWith(prefix, p3);
        Assert.StartsWith(prefix, p4);
        Assert.Equal("npm test", RalphPipelineService.DetectTestCommand(_tempDir));
    }

    [Fact]
    public async Task AutoInit_CreatesNewFolder_GitRepo_StarterFiles_AndAllowsWorktreeImmediately()
    {
        string brandNewFolder = Path.Combine(_tempDir, "doodle-jump-new");
        string queuePath = Path.Combine(_tempDir, "auto-queue.json");
        Assert.False(Directory.Exists(brandNewFolder));

        var job = RalphPipelineService.EnqueueJob(
            repoPath: brandNewFolder,
            featureSlug: "doodle-core",
            goal: "Create Doodle Jump HTML5 game",
            initTemplate: "js",
            overrideQueuePath: queuePath);

        Assert.True(Directory.Exists(Path.Combine(brandNewFolder, ".git")));
        Assert.True(File.Exists(Path.Combine(brandNewFolder, "package.json")));
        Assert.True(File.Exists(Path.Combine(brandNewFolder, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(brandNewFolder, "tests", "smoke.test.js")));
        Assert.Equal("npm test", job.TestCommand);

        // Immediately supports git worktree with zero manual git steps
        var (wt, branch, baseSha) = await RalphPipelineService.GitEnsureWorktreeAsync(brandNewFolder, "doodle-core");
        Assert.True(Directory.Exists(wt));
        Assert.Equal("feat/doodle-core", branch);
        Assert.False(string.IsNullOrWhiteSpace(baseSha));

        // Existing user files must never be overwritten if folder already has content without .git
        string existingDir = Path.Combine(_tempDir, "existing-no-git");
        Directory.CreateDirectory(existingDir);
        string userFile = Path.Combine(existingDir, "index.html");
        File.WriteAllText(userFile, "<h1>Keep Me</h1>");
        RalphPipelineService.EnsureGitRepositoryInitialized(existingDir, "js");
        Assert.True(Directory.Exists(Path.Combine(existingDir, ".git")));
        Assert.Equal("<h1>Keep Me</h1>", File.ReadAllText(userFile));
        Assert.False(File.Exists(Path.Combine(existingDir, "package.json")));

        // Dotnet xUnit scaffold creates valid .sln + src + tests and auto-detects `dotnet test --verbosity minimal`
        string dotnetFolder = Path.Combine(_tempDir, "order-service");
        var dotnetJob = RalphPipelineService.EnqueueJob(
            repoPath: dotnetFolder,
            featureSlug: "orders-api",
            goal: "Build C# OrderService with validation",
            initTemplate: "dotnet",
            overrideQueuePath: queuePath);
        Assert.Equal("dotnet test --verbosity minimal", dotnetJob.TestCommand);
        Assert.True(File.Exists(Path.Combine(dotnetFolder, "OrderService.sln")));
        Assert.True(File.Exists(Path.Combine(dotnetFolder, "src", "OrderService", "OrderService.csproj")));
        Assert.True(File.Exists(Path.Combine(dotnetFolder, "tests", "OrderService.Tests", "SmokeTests.cs")));
        Assert.True(File.Exists(Path.Combine(dotnetFolder, "AGENTS.md")));
        var (dotnetOk, dotnetOut) = await RalphPipelineService.RunDeterministicTestGateAsync(dotnetFolder, dotnetJob.TestCommand, 90);
        Assert.True(dotnetOk, $"Generated dotnet starter failed dotnet test:\n{dotnetOut}");
    }

    private sealed class BlockingUiSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            throw new InvalidOperationException("Sync helper must never capture or post back to UI SynchronizationContext!");
    }

    [Fact]
    public void SyncHelpers_NeverCaptureOrDeadlockUiSynchronizationContext()
    {
        var prev = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new BlockingUiSyncContext());
        try
        {
            Assert.True(RalphPipelineService.IsGitAvailable());
            string tfm = RalphPipelineService.DetectInstalledDotnetTfm();
            Assert.StartsWith("net", tfm);

            string folder = Path.Combine(_tempDir, "sync-ctx-safe");
            RalphPipelineService.EnsureGitRepositoryInitialized(folder, "blank");
            Assert.True(Directory.Exists(Path.Combine(folder, ".git")));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }
    }

    [Fact]
    public async Task RunProcessAsync_DeliversLarge50KBUtf8StdinWithoutWindowsCommandLineLimit()
    {
        string bigPayload = "Привет мир! " + new string('X', 50_000);
        var (rc, stdout, stderr) = await RalphPipelineService.RunProcessAsync(
            "node",
            ["-e", "const fs=require('fs'); const s=fs.readFileSync(0,'utf8'); console.log(s.length + ':' + s.startsWith('Привет мир!'));"],
            _tempDir,
            timeoutSec: 15,
            stdinText: bigPayload);

        Assert.Equal(0, rc);
        Assert.Equal($"{bigPayload.Length}:true", stdout.Trim());
        Assert.Equal("", stderr.Trim());
    }

    [Fact]
    public void Stage3QaTransitionAndPrompt_PreventSyntheticNanWhackAMoleLoops()
    {
        // Initial feature tasks -> go to Stage 3 QA
        Assert.Equal("stage3_qa", RalphPipelineService.DetermineNextStageAfterDev(["T1", "T2", "T3"]));
        // After fixing QA-exposed bugs (all QA tests now pass exit 0) -> go straight to Stage 4 Review
        Assert.Equal("stage4_review", RalphPipelineService.DetermineNextStageAfterDev(["FIX-QA-1"]));
        Assert.Equal("stage4_review", RalphPipelineService.DetermineNextStageAfterDev(["FIX-REVIEW-1"]));

        string qaPrompt = RalphPipelineService.BuildStage3QaPrompt(_tempDir, "+diff", "node --test", "tests/");
        Assert.Contains("DO NOT invent artificial fuzz/corruption tests", qaPrompt);
        Assert.Contains("DO NOT force unnecessary extra test files", qaPrompt);
    }

    [Fact]
    public void PreparePipelineWorkspaceFiles_OverwritesStaleMergedPipelineFilesOnSecondFeature_ButPreservesOnResume()
    {
        string pipeDir = Path.Combine(_tempDir, "wt-feature2", ".pipeline");
        Directory.CreateDirectory(pipeDir);
        // Simulate stale .pipeline/ left in main from Feature 1 (all tasks [x])
        File.WriteAllText(Path.Combine(pipeDir, "SPEC.md"), "# Old Feature 1 Spec");
        File.WriteAllText(Path.Combine(pipeDir, "TASKS.md"), "- [x] T1: Old done task\n");
        File.WriteAllText(Path.Combine(pipeDir, "PROGRESS.md"), "## Old progress\n");
        File.WriteAllText(Path.Combine(pipeDir, "REVIEW.md"), "STATUS: APPROVED\n");

        // External staged spec for Feature 2
        string extSpec = Path.Combine(_tempDir, "ext-feature2");
        Directory.CreateDirectory(extSpec);
        File.WriteAllText(Path.Combine(extSpec, "SPEC.md"), "# New Feature 2 SVG Sprites Spec");
        File.WriteAllText(Path.Combine(extSpec, "TASKS.md"), "- [ ] T1: Wire SVG sprites\n- [ ] T2: Add sprite tests\n");

        var job = new RalphQueueJob
        {
            FeatureSlug = "parrot-sprites",
            HybridFromSpec = true,
            ExternalSpecDir = extSpec,
            Stage = "stage2_dev",
            WorkspacePrepared = false
        };

        // First run prepares workspace: overwrites SPEC/TASKS and removes stale PROGRESS/REVIEW
        Assert.True(RalphPipelineService.PreparePipelineWorkspaceFiles(pipeDir, job));
        Assert.True(job.WorkspacePrepared);
        Assert.Contains("Feature 2 SVG Sprites", File.ReadAllText(Path.Combine(pipeDir, "SPEC.md")));
        var parsed = RalphPipelineService.ParseTasksMarkdown(File.ReadAllText(Path.Combine(pipeDir, "TASKS.md")));
        Assert.Equal(2, parsed.Count);
        Assert.All(parsed, t => Assert.False(t.Done));
        Assert.False(File.Exists(Path.Combine(pipeDir, "PROGRESS.md")));
        Assert.False(File.Exists(Path.Combine(pipeDir, "REVIEW.md")));

        // Mark T1 done, then simulate resume -> PreparePipelineWorkspaceFiles must NOT overwrite progress!
        RalphPipelineService.MarkTaskDone(Path.Combine(pipeDir, "TASKS.md"), "T1");
        Assert.False(RalphPipelineService.PreparePipelineWorkspaceFiles(pipeDir, job));
        var afterResume = RalphPipelineService.ParseTasksMarkdown(File.ReadAllText(Path.Combine(pipeDir, "TASKS.md")));
        Assert.True(afterResume[0].Done);
        Assert.False(afterResume[1].Done);
    }

    [Fact]
    public void Stage4TimeoutAndFollowUpReview_ScaleTimeoutForBalancedAndDetectMissingVerdict()
    {
        // Legacy 240s jobs automatically scale to 480s on Balanced/Ultra/non-Compact tiers and 300s on Compact
        Assert.Equal(480, RalphPipelineService.ResolveEffectiveStepTimeoutSec(240, "qwen4-35b-a3b-balanced"));
        Assert.Equal(480, RalphPipelineService.ResolveEffectiveStepTimeoutSec(240, ""));
        Assert.Equal(300, RalphPipelineService.ResolveEffectiveStepTimeoutSec(240, "qwen4-35b-a3b-compact"));
        Assert.Equal(600, RalphPipelineService.ResolveEffectiveStepTimeoutSec(600, "qwen4-35b-a3b-balanced"));
        Assert.Equal(480, new RalphQueueJob().TimeoutSec);

        // Partial preamble after timeout must NOT count as an explicit review verdict
        Assert.False(RalphPipelineService.HasExplicitReviewVerdict("I'll inspect the implementation files against the SPEC."));
        Assert.False(RalphPipelineService.HasExplicitReviewVerdict(""));
        Assert.True(RalphPipelineService.HasExplicitReviewVerdict("STATUS: APPROVED\n\n## Summary\nLooks good."));
        Assert.True(RalphPipelineService.HasExplicitReviewVerdict("STATUS: CHANGES_REQUESTED\n\n## Findings\n- Bug."));

        // Follow-up & retry Stage 4 prompts carry prior findings and concise guidance
        string followUp = RalphPipelineService.BuildStage4ReviewPrompt(
            _tempDir, "+diff", previousReviewText: "STATUS: CHANGES_REQUESTED\n- Fix nitro cap", conciseRetry: true);
        Assert.Contains("FOLLOW-UP re-review", followUp);
        Assert.Contains("Fix nitro cap", followUp);
        Assert.Contains("RETRY AFTER TIMEOUT", followUp);
    }
}
