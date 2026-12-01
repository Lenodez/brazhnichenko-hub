using System.Runtime.InteropServices;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public class LinuxCrossPlatformTests
{
    private static readonly ResolvedReleaseAsset[] SampleLinuxReleaseAssets =
    [
        new("llama-b12676-bin-ubuntu-cuda-13.5-x64.tar.gz", "https://example/cuda13-x64.tar.gz", 214_000_000),
        new("cudart-llama-b12676-bin-ubuntu-cuda-13.5-x64.tar.gz", "https://example/cudart13-x64.tar.gz", 423_000_000),
        new("llama-b12676-bin-ubuntu-cuda-12.8-x64.tar.gz", "https://example/cuda12-x64.tar.gz", 210_000_000),
        new("cudart-llama-b12676-bin-ubuntu-cuda-12.8-x64.tar.gz", "https://example/cudart12-x64.tar.gz", 566_000_000),
        new("llama-b12676-bin-ubuntu-cuda-13.5-arm64.tar.gz", "https://example/cuda13-arm64.tar.gz", 209_000_000),
        new("cudart-llama-b12676-bin-ubuntu-cuda-13.5-arm64.tar.gz", "https://example/cudart13-arm64.tar.gz", 533_000_000),
        new("llama-b12676-bin-ubuntu-rocm-10.0-x64.tar.gz", "https://example/rocm-x64.tar.gz", 263_000_000),
        new("llama-b12676-bin-ubuntu-vulkan-x64.tar.gz", "https://example/vulkan-x64.tar.gz", 35_000_000),
        new("llama-b12676-bin-ubuntu-vulkan-arm64.tar.gz", "https://example/vulkan-arm64.tar.gz", 28_000_000),
        new("llama-b12676-bin-ubuntu-x64.tar.gz", "https://example/cpu-x64.tar.gz", 22_000_000),
        new("llama-b12676-bin-ubuntu-arm64.tar.gz", "https://example/cpu-arm64.tar.gz", 18_000_000),
    ];

    [Fact]
    public void SelectLinuxLlamaPlan_PicksCuda13AndCudart_ForRtx5090()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 5090", 32, 64, 500);
        var plan = RuntimeInstaller.SelectLinuxLlamaPlan("b12676", SampleLinuxReleaseAssets, hw, Architecture.X64);
        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Assets.Count);
        Assert.Contains("cuda-13.5-x64", plan.Assets[0].Name);
        Assert.Contains("cudart-llama", plan.Assets[1].Name);
    }

    [Fact]
    public void SelectLinuxLlamaPlan_PicksCuda12AndCudart_ForRtx4080()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 300);
        var plan = RuntimeInstaller.SelectLinuxLlamaPlan("b12676", SampleLinuxReleaseAssets, hw, Architecture.X64);
        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Assets.Count);
        Assert.Contains("cuda-12.8-x64", plan.Assets[0].Name);
        Assert.Contains("cudart-llama-b12676-bin-ubuntu-cuda-12.8", plan.Assets[1].Name);
    }

    [Fact]
    public void SelectLinuxLlamaPlan_PicksRocm_ForAmdRadeon()
    {
        var hw = HardwareAdvisor.BuildProfile("AMD Radeon RX 7900 XTX", 24, 64, 500);
        Assert.False(RuntimeInstaller.IsNvidiaGpu(hw));
        Assert.True(RuntimeInstaller.IsAmdGpu(hw));
        var plan = RuntimeInstaller.SelectLinuxLlamaPlan("b12676", SampleLinuxReleaseAssets, hw, Architecture.X64);
        Assert.NotNull(plan);
        Assert.Single(plan!.Assets);
        Assert.Contains("rocm", plan.Assets[0].Name);
    }

    [Fact]
    public void SelectLinuxLlamaPlan_PicksVulkan_WhenNoNvidiaGpu()
    {
        var hw = HardwareAdvisor.BuildProfile("No NVIDIA GPU", 0, 16, 100);
        Assert.False(RuntimeInstaller.IsNvidiaGpu(hw));
        var plan = RuntimeInstaller.SelectLinuxLlamaPlan("b12676", SampleLinuxReleaseAssets, hw, Architecture.X64);
        Assert.NotNull(plan);
        Assert.Contains("vulkan-x64", plan!.Assets[0].Name);
    }

    [Fact]
    public void SelectLinuxLlamaPlan_PicksArm64Vulkan_OnLinuxArm64WithoutNvidia()
    {
        var hw = HardwareAdvisor.BuildProfile("CPU / Integrated", 0, 16, 100);
        var plan = RuntimeInstaller.SelectLinuxLlamaPlan("b12676", SampleLinuxReleaseAssets, hw, Architecture.Arm64);
        Assert.NotNull(plan);
        Assert.Contains("vulkan-arm64", plan!.Assets[0].Name);
    }

    [Fact]
    public void ParseLinuxMemInfo_ComputesUsedAndTotalGB()
    {
        const string sample = """
            MemTotal:       32768000 kB
            MemFree:         4000000 kB
            MemAvailable:   22000000 kB
            Buffers:          500000 kB
            """;
        var (used, total) = AiServiceManager.ParseLinuxMemInfo(sample);
        Assert.InRange(total, 31.0, 31.5);
        Assert.InRange(used, 10.0, 10.5);
    }

    [Fact]
    public void ParseSsListeningPids_ExtractsExactMatchingPids()
    {
        const string sample = """
            State   Recv-Q Send-Q Local Address:Port  Peer Address:Port Process
            LISTEN  0      128    127.0.0.1:18080     0.0.0.0:*         users:(("llama-server",pid=4242,fd=6))
            LISTEN  0      128    [::]:8188           [::]:*            users:(("python3",pid=9001,fd=8))
            LISTEN  0      128    127.0.0.1:22        0.0.0.0:*         users:(("sshd",pid=111,fd=3))
            """;
        var pids = AiServiceManager.ParseSsListeningPids(sample, [18080, 8188]);
        Assert.Contains(4242, pids);
        Assert.Contains(9001, pids);
        Assert.DoesNotContain(111, pids);
    }

    [Fact]
    public void SelectLinuxPiperAsset_MatchesArchitecture()
    {
        Assert.Equal("piper_linux_x86_64.tar.gz", LocalVoiceService.SelectLinuxPiperAsset(Architecture.X64));
        Assert.Equal("piper_linux_aarch64.tar.gz", LocalVoiceService.SelectLinuxPiperAsset(Architecture.Arm64));
    }

    [Fact]
    public void HubKnowledgeBase_IndexesLinuxGuide_AndRetrievesForUbuntuQuery()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 200);
        var corpus = HubKnowledgeBase.BuildLiveKnowledgeBase(hw, hfConnected: false, hfUser: null);
        Assert.Contains(corpus, c => c.Id == "linux-platform-guide");

        var hits = HubKnowledgeBase.Retrieve("как установить на ubuntu linux и создать ярлык", corpus, topK: 4);
        Assert.Contains(hits, h => h.Chunk.Id == "linux-platform-guide");
    }
}
