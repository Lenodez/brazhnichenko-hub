using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public class StrataEngineTests
{
    private const string SampleManifest = """
        linux-x86_64 0.1.70 strata-control-0.1.70-linux-x86_64.tar.gz f38d85bd5bd19393808e2bd0c7867e34c4fed968065371d77f37c11c451eeb6a 94828716
        macos-arm64 0.1.70 strata-control-0.1.70-macos-arm64.tar.gz 89038142753a78a0307527ff2724900cdee77d56960f8fd0c1f9be81ee8ce2d6 46002375
        windows-x86_64 0.1.70 strata-control-0.1.70-windows-x86_64.zip e820f85237464d8dcfbec3d65d39765a5b378a5f7de9067774c4d22781f6ed5a 68055221
        linux-aarch64 0.1.70 strata-control-0.1.70-linux-aarch64.tar.gz c28ee3f1cc769c4e5cbca1a6038af31a653fa087e05e22ab8ed970dcf36af1e1 78768639
        """;

    [Fact]
    public void EvaluateStrataHardwareSupport_WindowsNvidiaAndAmdSupported_IntelArcUnsupported()
    {
        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 200);
        var s4080 = RuntimeInstaller.EvaluateStrataHardwareSupport(rtx4080, isWindowsOverride: true, isMacOverride: false, isLinuxOverride: false);
        Assert.True(s4080.Supported);
        Assert.Contains("CUDA 12", s4080.BackendLabel);

        var rtx5080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 5080", 16, 32, 200);
        var s5080 = RuntimeInstaller.EvaluateStrataHardwareSupport(rtx5080, isWindowsOverride: true, isMacOverride: false, isLinuxOverride: false);
        Assert.True(s5080.Supported);
        Assert.Contains("CUDA 13", s5080.BackendLabel);

        var rx7900 = HardwareAdvisor.BuildProfile("AMD Radeon RX 7900 XTX", 24, 32, 200);
        var sAmd = RuntimeInstaller.EvaluateStrataHardwareSupport(rx7900, isWindowsOverride: true, isMacOverride: false, isLinuxOverride: false);
        Assert.True(sAmd.Supported);
        Assert.Contains("AMD HIP", sAmd.BackendLabel);

        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 16, 32, 200);
        var sArcWin = RuntimeInstaller.EvaluateStrataHardwareSupport(arc140v, isWindowsOverride: true, isMacOverride: false, isLinuxOverride: false);
        Assert.False(sArcWin.Supported);
        Assert.Contains("Linux", sArcWin.ReasonRu);

        var sArcLinux = RuntimeInstaller.EvaluateStrataHardwareSupport(arc140v, isWindowsOverride: false, isMacOverride: false, isLinuxOverride: true);
        Assert.True(sArcLinux.Supported);
        Assert.Contains("SYCL", sArcLinux.BackendLabel);

        var m4Max = HardwareAdvisor.BuildProfile("Apple M4 Max", 48, 64, 500);
        var sMac = RuntimeInstaller.EvaluateStrataHardwareSupport(m4Max, isWindowsOverride: false, isMacOverride: true, isLinuxOverride: false);
        Assert.True(sMac.Supported);
        Assert.Contains("Metal", sMac.BackendLabel);
    }

    [Fact]
    public void ParseStrataManifest_ExtractsAllPlatformsWithSha256()
    {
        var win = RuntimeInstaller.ParseStrataManifest(SampleManifest, "windows-x86_64");
        Assert.NotNull(win);
        Assert.Equal("0.1.70", win!.Version);
        Assert.Equal("strata-control-0.1.70-windows-x86_64.zip", win.FileName);
        Assert.Equal("e820f85237464d8dcfbec3d65d39765a5b378a5f7de9067774c4d22781f6ed5a", win.ExpectedSha256);
        Assert.Equal(68055221, win.SizeBytes);

        var mac = RuntimeInstaller.ParseStrataManifest(SampleManifest, "macos-arm64");
        Assert.NotNull(mac);
        Assert.EndsWith("macos-arm64.tar.gz", mac!.DownloadUrl);

        Assert.Null(RuntimeInstaller.ParseStrataManifest(SampleManifest, "unknown-platform"));
    }

    [Fact]
    public void ResolveLlmEngineForModel_RoutesStrataAndLlamaCorrectly()
    {
        // .strata files always require Strata
        Assert.Equal("strata", AiServiceManager.ResolveLlmEngineForModel("Inkling-2-Mini-SQ-15.strata", "llama", true, true, true));

        // Inkling GGUF prefers Strata in auto mode when supported & installed
        Assert.Equal("strata", AiServiceManager.ResolveLlmEngineForModel("Inkling-2-Mini-GSQ-RCO-IQ3_S.gguf", "auto", true, true, true));
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("Inkling-2-Mini-GSQ-RCO-IQ3_S.gguf", "llama", true, true, true));
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("Inkling-2-Mini-GSQ-RCO-IQ3_S.gguf", "auto", true, false, false));

        // Qwen3.6-35B-A3B uses llama.cpp in auto mode, Strata in "strata" mode
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("Qwen3.6-35B-A3B-Uncensored-HauhauCS-Aggressive-Q4_K_M.gguf", "auto", true, true, true));
        Assert.Equal("strata", AiServiceManager.ResolveLlmEngineForModel("Qwen3.6-35B-A3B-Uncensored-HauhauCS-Aggressive-Q4_K_M.gguf", "strata", true, true, true));

        // Non-Strata models always stay on llama.cpp even when backend mode is "strata"
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("Qwen3-4B-Instruct-2507-Q4_K_M.gguf", "strata", true, true, true));
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("gemma-3-12b-it-Q4_K_M.gguf", "strata", true, true, true));
    }

    [Fact]
    public void FriendlyLlmName_FormatsStrataModelsCleanly()
    {
        Assert.Contains("Inkling 2 Mini", AiServiceManager.FriendlyLlmName("Inkling-2-Mini-SQ-15.strata"));
        Assert.Contains("Strata", AiServiceManager.FriendlyLlmName("Inkling-2-Mini-SQ-10.strata"));
        Assert.Contains("IQ3_S", AiServiceManager.FriendlyLlmName("Inkling-2-Mini-GSQ-RCO-IQ3_S.gguf"));
        Assert.Contains("Qwen 3.8 Flash Next Coder", AiServiceManager.FriendlyLlmName("Qwen3.8-Flash-Next-GSQ-RCO-IQ1_M-00001-of-00002.gguf"));
    }

    [Fact]
    public void HardwareAdvisor_EvaluatesStrataModelsForRtxAndIntelArc()
    {
        var sq15 = ModelCatalog.All.Single(m => m.Id == "llm-inkling-2-mini-strata-sq15");
        var sq10 = ModelCatalog.All.Single(m => m.Id == "llm-inkling-2-mini-strata-sq10");
        var coder = ModelCatalog.All.Single(m => m.Id == "llm-qwen38-flash-next-coder-strata");

        // RTX 4080 16GB + 32GB RAM: SQ-15 fits 100% VRAM, Coder fits SSD+RAM+VRAM!
        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 200);
        var fitSq15 = HardwareAdvisor.EvaluateModel(sq15, rtx4080);
        Assert.Equal(ModelFitLevel.Ideal, fitSq15.Level);
        Assert.Equal(ModelPlacementGroup.FullVram, fitSq15.Placement);
        Assert.Contains("STRATA", fitSq15.BadgeText);

        var fitCoder = HardwareAdvisor.EvaluateModel(coder, rtx4080);
        Assert.Equal(ModelFitLevel.GoodWithOffload, fitCoder.Level);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, fitCoder.Placement);
        Assert.Contains("SSD+RAM", fitCoder.BadgeText);

        // RTX 3070 8GB + 32GB RAM: SQ-10 runs smoothly via VRAM+RAM expert router!
        var rtx3070 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 3070", 8, 32, 200);
        var fitSq10 = HardwareAdvisor.EvaluateModel(sq10, rtx3070);
        Assert.Equal(ModelFitLevel.GoodWithOffload, fitSq10.Level);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, fitSq10.Placement);

        // Windows Intel Arc 140V: honestly flagged as unsupported for Strata
        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 16, 32, 200);
        var fitArc = HardwareAdvisor.EvaluateModel(sq10, arc140v);
        Assert.Equal(ModelFitLevel.Unsupported, fitArc.Level);
        Assert.Contains("НЕТ STRATA", fitArc.BadgeText);
    }

    [Fact]
    public void Qwen4_35B_A3B_CatalogRoutingAuxiliaryFilterAndLlamaArgsWork()
    {
        // All 6 Qwen4-35B-A3B packs (3 Strata + 3 llama.cpp/Unsloth) exist with Vision & SSD working set
        string[] expectedIds =
        [
            "llm-qwen4-35b-a3b-strata-compact",
            "llm-qwen4-35b-a3b-strata-balanced",
            "llm-qwen4-35b-a3b-strata-ultra",
            "llm-qwen4-35b-a3b-unsloth-iq2xxs",
            "llm-qwen4-35b-a3b-unsloth-iq3xxs",
            "llm-qwen4-35b-a3b-unsloth-iq4xs"
        ];
        foreach (string id in expectedIds)
        {
            var m = ModelCatalog.FindById(id);
            Assert.NotNull(m);
            Assert.True(m!.IsMoe);
            Assert.True(m.HasVision);
            Assert.True(m.RamWorkingSetGB > 0 && m.RamWorkingSetGB < m.TotalSizeGB);
        }

        // Auxiliary files (PLE lookup tables, MTP draft, Vision shards, 00002 split shard) are hidden
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-PLE-Q4.gguf"));
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-PLE-Q8_0.gguf"));
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-MTP.strata"));
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-Vision.strata"));
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("mtp-Qwen4-35B-A3B-Q4_0.gguf"));
        Assert.True(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-UD-IQ3_XXS-00002-of-00002.gguf"));
        Assert.False(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-Compact.strata"));
        Assert.False(AiServiceManager.IsAuxiliaryLlmFile("Qwen4-35B-A3B-UD-IQ3_XXS-00001-of-00002.gguf"));

        // Engine routing: .strata -> strata; Unsloth GGUF -> llama in auto, strata in strata mode
        Assert.Equal("strata", AiServiceManager.ResolveLlmEngineForModel("Qwen4-35B-A3B-Balanced.strata", "llama", true, true, true));
        Assert.Equal("llama", AiServiceManager.ResolveLlmEngineForModel("Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf", "auto", true, true, true));
        Assert.Equal("strata", AiServiceManager.ResolveLlmEngineForModel("Qwen4-35B-A3B-UD-IQ4_XS-00001-of-00002.gguf", "strata", true, true, true));

        // Friendly names
        Assert.Contains("Qwen 4 35B-A3B", AiServiceManager.FriendlyLlmName("Qwen4-35B-A3B-Balanced.strata"));
        Assert.Contains("UD-IQ3_XXS", AiServiceManager.FriendlyLlmName("Qwen4-35B-A3B-UD-IQ3_XXS-00001-of-00002.gguf"));

        // Vision mmproj matching: strictly pairs Qwen4 <-> Qwen4, never Qwen3.6 <-> Qwen4
        string[] mmprojs =
        [
            @"D:\LocalAI\LLM\models\mmproj-Qwen3.6-35B-A3B-Uncensored-HauhauCS-Aggressive-f16.gguf",
            @"D:\LocalAI\LLM\models\mmproj-Qwen4-35B-A3B-F16.gguf"
        ];
        Assert.Equal(mmprojs[1], AiServiceManager.MatchMmprojPath("Qwen4-35B-A3B-UD-IQ3_XXS-00001-of-00002.gguf", mmprojs));
        Assert.Equal(mmprojs[0], AiServiceManager.MatchMmprojPath("Qwen3.6-35B-A3B-Uncensored-HauhauCS-Aggressive-Q4_K_M.gguf", mmprojs));
        Assert.Null(AiServiceManager.MatchMmprojPath("Qwen4-35B-A3B-UD-IQ3_XXS-00001-of-00002.gguf", [mmprojs[0]]));

        // Model-specific llama-server flags: Qwen4 gets --lazy-mode auto for SSD PLE table
        var q4Args = new List<string> { "--ctx-size", "32768" };
        AiServiceManager.ApplyModelSpecificLlamaArgs("Qwen4-35B-A3B-UD-IQ2_XXS-00001-of-00002.gguf", q4Args);
        Assert.Contains("--lazy-mode", q4Args);
        Assert.Contains("auto", q4Args);

        var explicitArgs = new List<string> { "--lazy-mode", "off" };
        AiServiceManager.ApplyModelSpecificLlamaArgs("Qwen4-35B-A3B-UD-IQ2_XXS-00001-of-00002.gguf", explicitArgs);
        Assert.Equal(["--lazy-mode", "off"], explicitArgs);

        var otherArgs = new List<string> { "--ctx-size", "32768" };
        AiServiceManager.ApplyModelSpecificLlamaArgs("Qwen3-8B-Q4_K_M.gguf", otherArgs);
        Assert.DoesNotContain("--lazy-mode", otherArgs);

        // HardwareAdvisor evaluation on Intel Arc 140V (16GB + 32GB RAM) and RTX 4080 (16GB + 32GB RAM)
        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 16, 32, 200);
        var fitArcIq2 = HardwareAdvisor.EvaluateModel(ModelCatalog.FindById("llm-qwen4-35b-a3b-unsloth-iq2xxs")!, arc140v);
        Assert.Equal(ModelFitLevel.Ideal, fitArcIq2.Level);
        Assert.Equal(ModelPlacementGroup.FullVram, fitArcIq2.Placement);
        Assert.Equal(262144, fitArcIq2.RecommendedCtxTokens);
        Assert.Equal("CTX ~256K", fitArcIq2.RecommendedCtxHint);
        Assert.Contains("PLE на SSD", fitArcIq2.ReasonRu);

        var fitArcIq3 = HardwareAdvisor.EvaluateModel(ModelCatalog.FindById("llm-qwen4-35b-a3b-unsloth-iq3xxs")!, arc140v);
        Assert.Equal(ModelFitLevel.GoodWithOffload, fitArcIq3.Level);

        var fitArcStrata = HardwareAdvisor.EvaluateModel(ModelCatalog.FindById("llm-qwen4-35b-a3b-strata-compact")!, arc140v);
        Assert.Equal(ModelFitLevel.Unsupported, fitArcStrata.Level);

        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 200);
        var fit4080Compact = HardwareAdvisor.EvaluateModel(ModelCatalog.FindById("llm-qwen4-35b-a3b-strata-compact")!, rtx4080);
        Assert.Equal(ModelFitLevel.Ideal, fit4080Compact.Level);
        var fit4080Balanced = HardwareAdvisor.EvaluateModel(ModelCatalog.FindById("llm-qwen4-35b-a3b-strata-balanced")!, rtx4080);
        Assert.Equal(ModelFitLevel.GoodWithOffload, fit4080Balanced.Level);
        Assert.Contains("SSD+RAM", fit4080Balanced.BadgeText);
    }

    [Fact]
    public void StrataVersionCheckAndQwen4Support_DetectsOldAndNewBundles()
    {
        Assert.True(RuntimeInstaller.CompareVersionStrings("0.1.70", "0.1.75.0") < 0);
        Assert.True(RuntimeInstaller.CompareVersionStrings("0.1.75.0", "0.1.75.0") == 0);
        Assert.True(RuntimeInstaller.CompareVersionStrings("0.1.75.2", "0.1.75.0") > 0);
        Assert.True(RuntimeInstaller.CompareVersionStrings("0.2.28", "0.1.75.2") > 0);
        Assert.True(RuntimeInstaller.CompareVersionStrings("v0.1.75.2", "0.1.75.2") == 0);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"strata-ver-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // Old 0.1.70 without qwen4_family.py -> unsupported
            File.WriteAllText(Path.Combine(tempRoot, "VERSION"), "0.1.70\n");
            Assert.Equal("0.1.70", RuntimeInstaller.GetInstalledStrataVersion(tempRoot));
            Assert.False(RuntimeInstaller.SupportsStrataQwen4(tempRoot));

            // Upgraded 0.1.75.2 -> supported
            File.WriteAllText(Path.Combine(tempRoot, "VERSION"), "0.1.75.2\n");
            Assert.Equal("0.1.75.2", RuntimeInstaller.GetInstalledStrataVersion(tempRoot));
            Assert.True(RuntimeInstaller.SupportsStrataQwen4(tempRoot));

            // Presence of qwen4_family.py also signals support even without VERSION
            File.Delete(Path.Combine(tempRoot, "VERSION"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "strata_control"));
            File.WriteAllText(Path.Combine(tempRoot, "strata_control", "qwen4_family.py"), "# qwen4 family");
            Assert.True(RuntimeInstaller.SupportsStrataQwen4(tempRoot));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CleanupMisclassifiedQwen4StrataCache_RemovesOnlyStaleInklingCaches()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"strata-cache-test-{Guid.NewGuid():N}");
        string launchDir = Path.Combine(tempRoot, "launch");
        string packsDir = Path.Combine(tempRoot, "packs");
        Directory.CreateDirectory(launchDir);
        Directory.CreateDirectory(packsDir);
        try
        {
            // Misclassified Qwen 4 launch config created by strata-control 0.1.70
            string staleJson = Path.Combine(launchDir, "sq-20-32k.json");
            string staleLog = Path.Combine(launchDir, "sq-20-32k.engine.log");
            File.WriteAllText(staleJson, """{"arch":"inkling2_loop","base_family":"inkling-2-mini","custom_source":"D:\\LocalLLM\\models\\Qwen4-35B-A3B-Balanced.strata"}""");
            File.WriteAllText(staleLog, "ERR open: manifest parse error");

            // Valid Inkling launch config -> must be preserved
            string validInkling = Path.Combine(launchDir, "sq-15-32k.json");
            File.WriteAllText(validInkling, """{"arch":"inkling2_loop","base_family":"inkling-2-mini","custom_source":"D:\\LocalLLM\\models\\Inkling-2-Mini-SQ-15.strata"}""");

            // Valid Qwen 4 launch config WITH existing vocab.json -> must be preserved
            string validTokDir = Path.Combine(packsDir, "qwen4-35b-a3b-balanced", "tokenizer");
            Directory.CreateDirectory(validTokDir);
            File.WriteAllText(Path.Combine(validTokDir, "vocab.json"), "{}");
            string validQwen4 = Path.Combine(launchDir, "qwen4-35b-32k.json");
            File.WriteAllText(validQwen4, System.Text.Json.JsonSerializer.Serialize(new
            {
                arch = "qwen4exp_q4_lite",
                model_name = "qwen4-35b-a3b-balanced",
                tokenizer = validTokDir
            }));

            // Broken Qwen 4 launch config pointing to a missing vocab.json -> must be removed so Strata rebuilds it
            string brokenQwen4 = Path.Combine(launchDir, "balanced-128k.json");
            File.WriteAllText(brokenQwen4, System.Text.Json.JsonSerializer.Serialize(new
            {
                arch = "qwen4exp_q4_lite",
                model_name = "qwen4-35b-a3b-balanced",
                tokenizer = Path.Combine(packsDir, "missing-pack", "tokenizer")
            }));

            // Misclassified pack dir vs valid pack dir
            string stalePack = Path.Combine(packsDir, "inkling-2-mini-custom-qwen4-35b-a3b-balanced");
            string validPack = Path.Combine(packsDir, "qwen4-35b-a3b-balanced");
            Directory.CreateDirectory(stalePack);
            Directory.CreateDirectory(validPack);

            int cleaned = AiServiceManager.CleanupMisclassifiedQwen4StrataCache(launchDir, packsDir);
            Assert.Equal(3, cleaned);
            Assert.False(File.Exists(staleJson));
            Assert.False(File.Exists(staleLog));
            Assert.False(File.Exists(brokenQwen4));
            Assert.False(Directory.Exists(stalePack));

            Assert.True(File.Exists(validInkling));
            Assert.True(File.Exists(validQwen4));
            Assert.True(Directory.Exists(validPack));

            // Verify all 3 Qwen 4 Strata catalog specs bundle the 4 tokenizer files and HasCompleteQwen4StrataTokenizer checks them
            foreach (string id in new[] { "llm-qwen4-35b-a3b-strata-compact", "llm-qwen4-35b-a3b-strata-balanced", "llm-qwen4-35b-a3b-strata-ultra" })
            {
                var spec = ModelCatalog.FindById(id)!;
                Assert.Contains(spec.Files, f => f.RelativeDest == "tokenizer/tokenizer.json");
                Assert.Contains(spec.Files, f => f.RelativeDest == "tokenizer/chat_template.jinja");
                Assert.Contains(spec.Files, f => f.RelativeDest == "tokenizer/tokenizer_config.json");
                Assert.Contains(spec.Files, f => f.RelativeDest == "tokenizer/generation_config.json");
            }

            string fakeModelPath = Path.Combine(tempRoot, "Qwen4-35B-A3B-Balanced.strata");
            Assert.False(AiServiceManager.HasCompleteQwen4StrataTokenizer(fakeModelPath));
            string fakeTokDir = Path.Combine(tempRoot, "tokenizer");
            Directory.CreateDirectory(fakeTokDir);
            foreach (var (name, expectedBytes, _) in AiServiceManager.Qwen4StrataTokenizerFiles)
            {
                using var fs = File.Create(Path.Combine(fakeTokDir, name));
                fs.SetLength(expectedBytes);
            }
            Assert.True(AiServiceManager.HasCompleteQwen4StrataTokenizer(fakeModelPath));

            // Verify ResolveQwen4StrataPleArg pins --ple q4 when only PLE-Q4 exists (fixes Compact on 32GB RAM)
            Assert.Null(AiServiceManager.ResolveQwen4StrataPleArg(fakeModelPath));
            File.WriteAllText(Path.Combine(tempRoot, "Qwen4-35B-A3B-PLE-Q4.gguf"), "q4");
            Assert.Equal("q4", AiServiceManager.ResolveQwen4StrataPleArg(fakeModelPath));
            File.WriteAllText(Path.Combine(tempRoot, "Qwen4-35B-A3B-PLE-Q8_0.gguf"), "q8");
            Assert.Null(AiServiceManager.ResolveQwen4StrataPleArg(fakeModelPath));
            File.Delete(Path.Combine(tempRoot, "Qwen4-35B-A3B-PLE-Q4.gguf"));
            Assert.Equal("q8", AiServiceManager.ResolveQwen4StrataPleArg(fakeModelPath));

            // Verify Effort + Anti-Loop mapping (including Compact-specific medium -> native low + 3072) and run-defaults.json writer
            Assert.Equal(("high", 3072), AiServiceManager.ResolveStrataEffortAndBudget("medium", 0, antiLoop: true, isCompactModel: false));
            Assert.Equal(("low", 3072), AiServiceManager.ResolveStrataEffortAndBudget("medium", 0, antiLoop: true, isCompactModel: true));
            Assert.Equal(("low", 1536), AiServiceManager.ResolveStrataEffortAndBudget("low", 0, antiLoop: true, isCompactModel: true));
            Assert.Equal(("off", 0), AiServiceManager.ResolveStrataEffortAndBudget("off", 4096, antiLoop: true, isCompactModel: true));
            Assert.Equal(("high", 6144), AiServiceManager.ResolveStrataEffortAndBudget("high", 0, antiLoop: true, isCompactModel: true));
            Assert.Equal(("xhigh", 0), AiServiceManager.ResolveStrataEffortAndBudget("xhigh", 0, antiLoop: true, isCompactModel: true));

            // Selecting "medium" preset automatically enables Anti-Loop and disables Loop 2x (keeps fast MTP active)
            var presetCfg = new HubConfigData { StrataEffort = "off", StrataAntiLoop = false, StrataQwen4Loop = true };
            Assert.True(AiServiceManager.ApplyStrataEffortPreset(presetCfg, "medium"));
            Assert.Equal("medium", presetCfg.StrataEffort);
            Assert.True(presetCfg.StrataAntiLoop);
            Assert.False(presetCfg.StrataQwen4Loop);

            // Selecting another level keeps companion checkboxes untouched
            presetCfg.StrataAntiLoop = false;
            presetCfg.StrataQwen4Loop = true;
            Assert.False(AiServiceManager.ApplyStrataEffortPreset(presetCfg, "low"));
            Assert.Equal("low", presetCfg.StrataEffort);
            Assert.False(presetCfg.StrataAntiLoop);
            Assert.True(presetCfg.StrataQwen4Loop);

            // Verify fp16 KV preference policy for Qwen 4 .strata builds
            Assert.True(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Compact.strata", 131072, 16.0));
            Assert.True(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Compact.strata", 0, 16.0));
            Assert.False(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Compact.strata", 131072, 12.0));
            Assert.True(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Compact.strata", 65536, 12.0));
            Assert.False(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Balanced.strata", 131072, 16.0));
            Assert.True(AiServiceManager.ShouldPreferStrataFp16Kv("Qwen4-35B-A3B-Balanced.strata", 131072, 24.0));

            string defaultsPath = Path.Combine(tempRoot, "run-defaults.json");
            AiServiceManager.WriteStrataRunDefaults(3072, antiLoop: true, temperature: 1.0, overridePath: defaultsPath);
            var defJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(defaultsPath))!.AsObject();
            Assert.Equal(3072, defJson["reasoning_budget_tokens"]!.GetValue<int>());
            Assert.Equal(1.0, defJson["sampling"]!["temperature"]!.GetValue<double>());
            Assert.Equal(20, defJson["sampling"]!["top_k"]!.GetValue<int>());

            // Verify server-side anti-loop launch config patcher:
            // Thinking mode uses reasoning_loop_recovery="recover", reasoning_close_retry=true, parallel=1,
            // reasoning_effort + effort, fp16 KV upgrade, and official Qwen 4 sampling (NO repetition_penalty!)
            string baseLaunchJson = """
                {
                  "exe": "component:strata-q4-lite/strata-q4-lite",
                  "args": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Compact.strata", "--max-ctx", "131072", "--kv", "int8"],
                  "args_written": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Compact.strata", "--max-ctx", "131072", "--kv", "int8"],
                  "args_derived": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Compact.strata", "--max-ctx", "131072", "--kv", "int8"],
                  "port": 18080,
                  "effort": "high"
                }
                """;
            string patchedText = AiServiceManager.BuildPatchedStrataLaunchConfig(
                baseLaunchJson, port: 18080, ctxSize: 262144, cliEffort: "low",
                reasoningBudgetTokens: 3072, antiLoop: true, temperature: 1.0,
                preferSingleSlot: true, preferFp16Kv: true);
            var patched = System.Text.Json.Nodes.JsonNode.Parse(patchedText)!.AsObject();
            Assert.Equal("recover", patched["reasoning_loop_recovery"]!.GetValue<string>());
            Assert.True(patched["reasoning_close_retry"]!.GetValue<bool>());
            Assert.Equal(1, patched["parallel"]!.GetValue<int>());
            Assert.Equal("low", patched["effort"]!.GetValue<string>());
            Assert.Equal("low", patched["reasoning_effort"]!.GetValue<string>());
            Assert.Equal(3072, patched["reasoning_budget_tokens"]!.GetValue<int>());
            Assert.Equal(1.0, patched["sampling"]!["temperature"]!.GetValue<double>());
            Assert.Equal(0.95, patched["sampling"]!["top_p"]!.GetValue<double>());
            Assert.Null(patched["sampling"]!["repetition_penalty"]);
            Assert.Null(patched["sampling"]!["presence_penalty"]);
            Assert.Equal("262144", patched["args"]![3]!.GetValue<string>());
            Assert.Equal("fp16", patched["args"]![5]!.GetValue<string>());
            Assert.Equal("fp16", patched["args_written"]![5]!.GetValue<string>());
            Assert.Equal("fp16", patched["args_derived"]![5]!.GetValue<string>());

            // Verify offload tuning policy for Balanced/Ultra on VRAM that spills experts to RAM
            Assert.Equal((true, 1024, 65536), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Balanced.strata", 0, 16.0));
            Assert.Equal((true, 1024, 131072), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Balanced.strata", 131072, 16.0));
            Assert.Equal((false, 0, 0), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Balanced.strata", 0, 24.0));
            Assert.Equal((false, 0, 0), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Compact.strata", 0, 16.0));
            Assert.Equal((true, 1024, 65536), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Ultra.strata", 0, 24.0));
            Assert.Equal((false, 0, 0), AiServiceManager.ResolveStrataOffloadTuning("Qwen4-35B-A3B-Ultra.strata", 0, 32.0));

            // Verify Balanced offload launch patching (MTP OFF, --vram-reserve 1024, --max-ctx 65536, int8 KV kept)
            string balancedLaunchJson = """
                {
                  "exe": "component:strata-q4-lite/strata-q4-lite",
                  "args": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Balanced.strata", "--max-ctx", "131072", "--kv", "int8", "--mtp", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-MTP.strata", "--spec", "2"],
                  "args_written": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Balanced.strata", "--max-ctx", "131072", "--kv", "int8"],
                  "args_derived": ["--model", "D:\\LocalLLM\\models\\Qwen4-35B-A3B-Balanced.strata", "--max-ctx", "131072", "--kv", "int8"],
                  "qwen4_mtp": "D:\\LocalLLM\\models\\Qwen4-35B-A3B-MTP.strata",
                  "qwen4_mtp_mode": "auto",
                  "port": 18080,
                  "effort": "high"
                }
                """;
            string patchedBalancedText = AiServiceManager.BuildPatchedStrataLaunchConfig(
                balancedLaunchJson, port: 18080, ctxSize: 65536, cliEffort: "low",
                reasoningBudgetTokens: 3072, antiLoop: true, temperature: 1.0,
                preferSingleSlot: true, preferFp16Kv: false,
                disableMtp: true, vramReserveMiB: 1024);
            var patchedBalanced = System.Text.Json.Nodes.JsonNode.Parse(patchedBalancedText)!.AsObject();
            Assert.Equal("off", patchedBalanced["qwen4_mtp_mode"]!.GetValue<string>());
            Assert.Equal("off", patchedBalanced["drafting"]!.GetValue<string>());
            Assert.Null(patchedBalanced["qwen4_mtp"]);
            Assert.Equal("low", patchedBalanced["effort"]!.GetValue<string>());
            Assert.Equal("low", patchedBalanced["reasoning_effort"]!.GetValue<string>());
            var balArgs = patchedBalanced["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            Assert.DoesNotContain("--mtp", balArgs);
            Assert.DoesNotContain("--spec", balArgs);
            Assert.Contains("65536", balArgs);
            Assert.Contains("int8", balArgs);
            Assert.Contains("--vram-reserve", balArgs);
            Assert.Contains("1024", balArgs);

            // Non-thinking mode (effort=off) uses official Qwen 4 instruct sampling (temp 0.7, top_p 0.8, presence_penalty 1.5)
            string patchedOffText = AiServiceManager.BuildPatchedStrataLaunchConfig(
                baseLaunchJson, port: 18080, ctxSize: 131072, cliEffort: "off",
                reasoningBudgetTokens: 0, antiLoop: true);
            var patchedOff = System.Text.Json.Nodes.JsonNode.Parse(patchedOffText)!.AsObject();
            Assert.Equal(0.7, patchedOff["sampling"]!["temperature"]!.GetValue<double>());
            Assert.Equal(0.8, patchedOff["sampling"]!["top_p"]!.GetValue<double>());
            Assert.Equal(1.5, patchedOff["sampling"]!["presence_penalty"]!.GetValue<double>());
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
