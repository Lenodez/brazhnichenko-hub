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
}
