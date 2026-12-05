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
}
