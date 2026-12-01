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
}
