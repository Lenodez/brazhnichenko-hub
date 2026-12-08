using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class AgentHarnessTests : IDisposable
{
    private readonly string _tempDir;
    private const string FakeMcpExe = @"C:\Tools\BrazhnichenkoHub\LocalAIHub.Mcp.exe";

    public AgentHarnessTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LocalAIHub_HarnessTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void SupportedHarnesses_IncludesTop5CodingHarnessesAndDesktopClients()
    {
        var list = AgentHarnessService.GetSupportedHarnesses(FakeMcpExe);
        var top5 = list.Where(h => h.Category == "top5").Select(h => h.Id).ToArray();

        Assert.Equal(5, top5.Length);
        Assert.Contains("claude_code", top5);
        Assert.Contains("cursor", top5);
        Assert.Contains("codex_cli", top5);
        Assert.Contains("windsurf", top5);
        Assert.Contains("vscode", top5);

        Assert.Contains(list, h => h.Id == "antigravity" && h.Category == "bonus");
        Assert.Contains(list, h => h.Id == "claude_desktop" && h.Category == "bonus");
    }

    [Theory]
    [InlineData("claude_code")]
    [InlineData("cursor")]
    [InlineData("windsurf")]
    [InlineData("antigravity")]
    [InlineData("claude_desktop")]
    public void ConnectAndDisconnect_JsonMcpServers_PreservesExistingServersAndKeys(string harnessId)
    {
        string cfgPath = Path.Combine(_tempDir, $"{harnessId}.json");
        File.WriteAllText(cfgPath, """
            {
              "theme": "dark",
              "mcpServers": {
                "existing-server": {
                  "command": "npx",
                  "args": ["-y", "@modelcontextprotocol/server-filesystem"]
                }
              }
            }
            """);

        var descriptor = AgentHarnessService.GetSupportedHarnesses(FakeMcpExe).First(h => h.Id == harnessId);
        Assert.False(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        var (ok, _) = AgentHarnessService.ConnectHarnessMcp(harnessId, cfgPath, FakeMcpExe);
        Assert.True(ok);
        Assert.True(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        var root = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        Assert.Equal("dark", root["theme"]?.GetValue<string>());
        var servers = root["mcpServers"]!.AsObject();
        Assert.True(servers.ContainsKey("existing-server"));
        Assert.True(servers.ContainsKey(AgentHarnessService.ServerKeyJson));
        Assert.Equal(FakeMcpExe, servers[AgentHarnessService.ServerKeyJson]!["command"]?.GetValue<string>());

        var (discOk, _) = AgentHarnessService.DisconnectHarnessMcp(harnessId, cfgPath);
        Assert.True(discOk);
        Assert.False(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        var rootAfter = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        Assert.Equal("dark", rootAfter["theme"]?.GetValue<string>());
        Assert.True(rootAfter["mcpServers"]!.AsObject().ContainsKey("existing-server"));
        Assert.False(rootAfter["mcpServers"]!.AsObject().ContainsKey(AgentHarnessService.ServerKeyJson));
    }

    [Fact]
    public void ConnectAndDisconnect_VsCodeServersFormat_AddsStdioTypeAndPreservesExisting()
    {
        string cfgPath = Path.Combine(_tempDir, "vscode-mcp.json");
        File.WriteAllText(cfgPath, """
            {
              "servers": {
                "github": { "type": "http", "url": "https://api.githubcopilot.com/mcp/" }
              }
            }
            """);

        var descriptor = AgentHarnessService.GetSupportedHarnesses(FakeMcpExe).First(h => h.Id == "vscode");
        var (ok, _) = AgentHarnessService.ConnectHarnessMcp("vscode", cfgPath, FakeMcpExe);
        Assert.True(ok);
        Assert.True(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        var root = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        var servers = root["servers"]!.AsObject();
        Assert.True(servers.ContainsKey("github"));
        var hub = servers[AgentHarnessService.ServerKeyJson]!.AsObject();
        Assert.Equal("stdio", hub["type"]?.GetValue<string>());
        Assert.Equal(FakeMcpExe, hub["command"]?.GetValue<string>());

        var (discOk, _) = AgentHarnessService.DisconnectHarnessMcp("vscode", cfgPath);
        Assert.True(discOk);
        Assert.False(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        var rootAfter = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        Assert.True(rootAfter["servers"]!.AsObject().ContainsKey("github"));
    }

    [Fact]
    public void ConnectAndDisconnect_CodexToml_PreservesOtherSectionsAndIsIdempotent()
    {
        string cfgPath = Path.Combine(_tempDir, "config.toml");
        File.WriteAllText(cfgPath, """
            model = "gpt-5"

            [mcp_servers.other_tool]
            command = "other.exe"
            args = []
            """);

        var descriptor = AgentHarnessService.GetSupportedHarnesses(FakeMcpExe).First(h => h.Id == "codex_cli");
        Assert.False(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        // Connect twice — must remain idempotent with exactly one section
        Assert.True(AgentHarnessService.ConnectHarnessMcp("codex_cli", cfgPath, FakeMcpExe).Success);
        Assert.True(AgentHarnessService.ConnectHarnessMcp("codex_cli", cfgPath, FakeMcpExe).Success);
        Assert.True(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        string toml = File.ReadAllText(cfgPath);
        Assert.Contains("model = \"gpt-5\"", toml);
        Assert.Contains("[mcp_servers.other_tool]", toml);
        Assert.Equal(1, toml.Split("[mcp_servers.brazhnichenko_hub]").Length - 1);

        // Disconnect removes only our section
        Assert.True(AgentHarnessService.DisconnectHarnessMcp("codex_cli", cfgPath).Success);
        Assert.False(AgentHarnessService.IsHarnessConnected(descriptor, cfgPath));

        string cleaned = File.ReadAllText(cfgPath);
        Assert.Contains("model = \"gpt-5\"", cleaned);
        Assert.Contains("[mcp_servers.other_tool]", cleaned);
        Assert.DoesNotContain("[mcp_servers.brazhnichenko_hub]", cleaned);
    }

    [Fact]
    public void BuildDelegationPlaybookAndPythonScript_ContainRequiredProtocolAndEndpoints()
    {
        string md = AgentHarnessService.BuildDelegationPlaybookMarkdown("Qwen3.8-27B-Q4_K_M.gguf", "llama.cpp", 18080);
        Assert.Contains("delegate_to_local_llm", md);
        Assert.Contains("get_engine_connection_info", md);
        Assert.Contains("http://127.0.0.1:18080/v1", md);
        Assert.Contains("Qwen3.8-27B-Q4_K_M", md);
        Assert.Contains("local-subagent.py", md);

        string py = AgentHarnessService.BuildDelegationPythonScript(18080, "Qwen3.8-27B-Q4_K_M.gguf");
        Assert.Contains("#!/usr/bin/env python3", py);
        Assert.Contains("http://127.0.0.1:18080/v1", py);
        Assert.Contains("Qwen3.8-27B-Q4_K_M", py);
        Assert.Contains("def strip_think(", py);
        Assert.Contains("/chat/completions", py);
        Assert.DoesNotContain("\\\"\\\"\\\"", py);
    }

    [Theory]
    [InlineData("openai", "http://127.0.0.1:18080/v1")]
    [InlineData("claude_code", "ANTHROPIC_BASE_URL")]
    [InlineData("codex_cli", "[model_providers.brazhnichenko_hub]")]
    [InlineData("cline_opencode", "@ai-sdk/openai-compatible")]
    public void BuildEngineSnippet_GeneratesTargetSpecificConfig(string target, string expectedToken)
    {
        string snippet = AgentHarnessService.BuildEngineSnippet(target, 18080, "Inkling-2-Mini.strata", "⚡ Strata MoE");
        Assert.Contains(expectedToken, snippet);
        Assert.Contains("Inkling-2-Mini", snippet);
    }

    [Fact]
    public void ConnectAndDisconnectModelHarness_PiAndOpenCode_PreserveExistingProviders()
    {
        // 1. pi (~/.pi/agent/models.json)
        string piPath = Path.Combine(_tempDir, "pi_models.json");
        File.WriteAllText(piPath, """
            {
              "providers": {
                "existing-cloud": {
                  "baseUrl": "https://api.example.com/v1",
                  "api": "openai-completions"
                }
              }
            }
            """);

        var piDesc = AgentHarnessService.GetSupportedModelHarnesses().Single(h => h.Id == "pi");
        Assert.False(AgentHarnessService.IsModelHarnessConnected(piDesc, piPath));

        var (piOk, _) = AgentHarnessService.ConnectModelHarness("pi", 18080, "Qwen4-35B-A3B-UD-IQ2_XXS-00001-of-00002.gguf", 32768, piPath);
        Assert.True(piOk);
        Assert.True(AgentHarnessService.IsModelHarnessConnected(piDesc, piPath));

        var piRoot = JsonNode.Parse(File.ReadAllText(piPath))!.AsObject();
        var piProviders = piRoot["providers"]!.AsObject();
        Assert.True(piProviders.ContainsKey("existing-cloud"));
        Assert.Equal("http://127.0.0.1:18080/v1", piProviders["brazhnichenko-hub"]!["baseUrl"]!.GetValue<string>());
        Assert.Equal("openai-completions", piProviders["brazhnichenko-hub"]!["api"]!.GetValue<string>());
        Assert.False(piProviders["brazhnichenko-hub"]!["compat"]!["supportsDeveloperRole"]!.GetValue<bool>());
        Assert.False(piProviders["brazhnichenko-hub"]!["compat"]!["supportsReasoningEffort"]!.GetValue<bool>());

        Assert.True(AgentHarnessService.DisconnectModelHarness("pi", piPath).Ok);
        Assert.False(AgentHarnessService.IsModelHarnessConnected(piDesc, piPath));
        Assert.True(JsonNode.Parse(File.ReadAllText(piPath))!["providers"]!.AsObject().ContainsKey("existing-cloud"));

        // 2. OpenCode (~/.config/opencode/opencode.json)
        string ocPath = Path.Combine(_tempDir, "opencode.json");
        File.WriteAllText(ocPath, """
            {
              "provider": {
                "anthropic": { "name": "Anthropic" }
              }
            }
            """);

        var ocDesc = AgentHarnessService.GetSupportedModelHarnesses().Single(h => h.Id == "opencode");
        var (ocOk, _) = AgentHarnessService.ConnectModelHarness("opencode", 18080, "Qwen4-35B-A3B-Balanced.strata", 65536, ocPath);
        Assert.True(ocOk);
        Assert.True(AgentHarnessService.IsModelHarnessConnected(ocDesc, ocPath));

        var ocRoot = JsonNode.Parse(File.ReadAllText(ocPath))!.AsObject();
        Assert.True(ocRoot["provider"]!.AsObject().ContainsKey("anthropic"));
        Assert.Equal("@ai-sdk/openai-compatible", ocRoot["provider"]!["brazhnichenko-hub"]!["npm"]!.GetValue<string>());
        Assert.Equal("brazhnichenko-hub/Qwen4-35B-A3B-Balanced", ocRoot["model"]!.GetValue<string>());

        Assert.True(AgentHarnessService.DisconnectModelHarness("opencode", ocPath).Ok);
        Assert.False(AgentHarnessService.IsModelHarnessConnected(ocDesc, ocPath));
        Assert.Null(JsonNode.Parse(File.ReadAllText(ocPath))!.AsObject()["model"]);
    }

    [Theory]
    [InlineData("aider", "openai-api-base: http://127.0.0.1:18080/v1")]
    [InlineData("continue", "apiBase: \"http://127.0.0.1:18080/v1\"")]
    [InlineData("goose", "OPENAI_HOST: http://127.0.0.1:18080")]
    public void ConnectAndDisconnectModelHarness_YamlHarnesses_RoundTripCleanly(string harnessId, string expectedLine)
    {
        string cfgPath = Path.Combine(_tempDir, $"{harnessId}.yaml");
        var desc = AgentHarnessService.GetSupportedModelHarnesses().Single(h => h.Id == harnessId);

        var (ok, _) = AgentHarnessService.ConnectModelHarness(harnessId, 18080, "Qwen4-35B-A3B-Compact.strata", 32768, cfgPath);
        Assert.True(ok);
        Assert.True(AgentHarnessService.IsModelHarnessConnected(desc, cfgPath));

        string content = File.ReadAllText(cfgPath);
        Assert.Contains(expectedLine, content);
        Assert.Contains("Qwen4-35B-A3B-Compact", content);

        Assert.True(AgentHarnessService.DisconnectModelHarness(harnessId, cfgPath).Ok);
        Assert.False(AgentHarnessService.IsModelHarnessConnected(desc, cfgPath));
    }

    [Fact]
    public void BuildModelHarnessGuide_AdaptsContextAndCacheAdviceToHardware()
    {
        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 16, 32, 200);
        var guideArc = AgentHarnessService.BuildModelHarnessGuide("pi", 18080, "Qwen4-35B-A3B-UD-IQ2_XXS-00001-of-00002.gguf", arc140v, engineRunning: false);
        Assert.Contains("pi --model brazhnichenko-hub/", guideArc.LaunchCommand);
        Assert.Contains("Vulkan", guideArc.HardwareAdviceRu);
        Assert.Contains("Qwen 4", guideArc.HardwareAdviceRu);
        Assert.Contains("Запустить движок", guideArc.NextStepsRu);

        var rtx4090 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4090", 24, 64, 500);
        var guide4090 = AgentHarnessService.BuildModelHarnessGuide("opencode", 18080, "Qwen4-35B-A3B-Balanced.strata", rtx4090, engineRunning: true);
        Assert.Equal("opencode", guide4090.LaunchCommand);
        Assert.True(guide4090.RecommendedContextTokens >= 131072);
        Assert.Contains("24+ ГБ", guide4090.HardwareAdviceRu);

        // Live engine max_context takes precedence when LlmCtxSize == 0, and ConnectModelHarness supports up to 1M
        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 200);
        Assert.Equal(524288, AgentHarnessService.ComputeRecommendedHarnessContext(rtx4080, "Qwen4-35B-A3B-Compact.strata", liveEngineMaxContext: 524288));
        Assert.Equal(131072, AgentHarnessService.ComputeRecommendedHarnessContext(rtx4080, "Qwen4-35B-A3B-Compact.strata", liveEngineMaxContext: null));

        string oc1m = Path.Combine(_tempDir, "opencode_1m.json");
        var (ok1m, _) = AgentHarnessService.ConnectModelHarness("opencode", 18080, "Qwen4-35B-A3B-Compact.strata", 1_048_576, oc1m);
        Assert.True(ok1m);
        var limitObj = JsonNode.Parse(File.ReadAllText(oc1m))!["provider"]!["brazhnichenko-hub"]!["models"]!["Qwen4-35B-A3B-Compact"]!["limit"]!;
        Assert.Equal(1_048_576, limitObj["context"]!.GetValue<int>());
        Assert.Equal(32768, limitObj["output"]!.GetValue<int>());
        Assert.Null(JsonNode.Parse(File.ReadAllText(oc1m))!["provider"]!["brazhnichenko-hub"]!["models"]!["Qwen4-35B-A3B-Compact"]!["options"]);
    }

    [Fact]
    public void ResolveAntigravityMcpConfigPath_PrefersV2ConfigDirectory_AndHandlesEmptyFile()
    {
        string fakeHome = Path.Combine(_tempDir, "home-agy");
        Directory.CreateDirectory(Path.Combine(fakeHome, ".gemini", "antigravity"));
        Assert.EndsWith(Path.Combine(".gemini", "antigravity", "mcp_config.json"),
            AgentHarnessService.ResolveAntigravityMcpConfigPath(fakeHome));

        string v2Dir = Path.Combine(fakeHome, ".gemini", "config");
        Directory.CreateDirectory(v2Dir);
        string v2Cfg = AgentHarnessService.ResolveAntigravityMcpConfigPath(fakeHome);
        Assert.Equal(Path.Combine(v2Dir, "mcp_config.json"), v2Cfg);

        File.WriteAllText(v2Cfg, "");
        var (ok, _) = AgentHarnessService.ConnectHarnessMcp("antigravity", v2Cfg, @"C:\Tools\LocalAIHub.Mcp.exe");
        Assert.True(ok);
        var root = JsonNode.Parse(File.ReadAllText(v2Cfg))!.AsObject();
        Assert.Equal(@"C:\Tools\LocalAIHub.Mcp.exe", root["mcpServers"]!["brazhnichenko-hub"]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void FreeHand_McpAndModelConnectors_UseSnakeCaseMcpServersAndPreserveExistingKeys()
    {
        Assert.Equal("/mnt/c/Users/test/LocalAIHub.Mcp.exe",
            AgentHarnessService.ConvertWindowsPathToWslPath(@"C:\Users\test\LocalAIHub.Mcp.exe"));
        Assert.Equal("/usr/local/bin/mcp",
            AgentHarnessService.ConvertWindowsPathToWslPath("/usr/local/bin/mcp"));

        var mcpDesc = AgentHarnessService.GetSupportedHarnesses(FakeMcpExe).Single(h => h.Id == "freehand");
        var modelDesc = AgentHarnessService.GetSupportedModelHarnesses().Single(h => h.Id == "freehand");
        Assert.Equal("json_freehand_mcp", mcpDesc.Format);
        Assert.Equal("json_freehand", modelDesc.Format);

        string cfgPath = Path.Combine(_tempDir, ".freehand", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cfgPath)!);
        File.WriteAllText(cfgPath, """
            {
              "trusted_dirs": ["/home/dev/project"],
              "connections": {
                "existing": { "name": "Existing", "config": { "provider": "openai-responses" } }
              }
            }
            """);

        // 1. Connect MCP -> writes under snake_case "mcp_servers"
        var (mcpOk, _) = AgentHarnessService.ConnectHarnessMcp("freehand", cfgPath, FakeMcpExe);
        Assert.True(mcpOk);
        Assert.True(AgentHarnessService.IsHarnessConnected(mcpDesc, cfgPath));

        // 2. Connect Local Model -> writes openai-chat + auth=none + connections["brazhnichenko-hub"] without touching mcp_servers
        var (modOk, _) = AgentHarnessService.ConnectModelHarness("freehand", 18080, "Qwen4-35B-A3B-Balanced.strata", 65536, cfgPath);
        Assert.True(modOk);
        Assert.True(AgentHarnessService.IsModelHarnessConnected(modelDesc, cfgPath));

        var root = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
        Assert.Equal(FakeMcpExe, root["mcp_servers"]!["brazhnichenko-hub"]!["command"]!.GetValue<string>());
        Assert.Equal("openai-chat", root["provider"]!.GetValue<string>());
        Assert.Equal("http://127.0.0.1:18080/v1", root["api_base"]!.GetValue<string>());
        Assert.Equal("none", root["auth"]!.GetValue<string>());
        Assert.Equal("qwen4-35b-a3b-balanced", root["model"]!.GetValue<string>());
        Assert.Equal("low", root["reasoning_effort"]!.GetValue<string>());
        Assert.Equal("brazhnichenko-hub", root["active_connection"]!.GetValue<string>());
        Assert.NotNull(root["connections"]!["existing"]);
        Assert.NotNull(root["connections"]!["brazhnichenko-hub"]);
        Assert.Single(root["trusted_dirs"]!.AsArray());

        // 3. Disconnect Model -> preserves mcp_servers and existing connection
        Assert.True(AgentHarnessService.DisconnectModelHarness("freehand", cfgPath).Ok);
        Assert.False(AgentHarnessService.IsModelHarnessConnected(modelDesc, cfgPath));
        Assert.True(AgentHarnessService.IsHarnessConnected(mcpDesc, cfgPath));

        // 4. Disconnect MCP -> cleans mcp_servers
        Assert.True(AgentHarnessService.DisconnectHarnessMcp("freehand", cfgPath).Success);
        Assert.False(AgentHarnessService.IsHarnessConnected(mcpDesc, cfgPath));

        // 5. Snippet & Guide
        string snippet = AgentHarnessService.BuildEngineSnippet("freehand", 18080, "Qwen4-35B-A3B-Balanced.strata", "Strata");
        Assert.Contains("\"provider\": \"openai-chat\"", snippet);
        Assert.Contains("qwen4-35b-a3b-balanced", snippet);
        var guide = AgentHarnessService.BuildModelHarnessGuide("freehand", 18080, "Qwen4-35B-A3B-Balanced.strata", null, engineRunning: true);
        Assert.Equal("freehand", guide.LaunchCommand);
        Assert.Contains("WSL2", guide.NextStepsRu);
    }
}
