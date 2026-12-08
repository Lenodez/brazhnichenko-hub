using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LocalAIHub.Services;

public sealed record HarnessDescriptor(
    string Id,
    string Name,
    string Category,      // "top5" | "bonus"
    string Format,        // "json_mcpServers" | "json_vscode_servers" | "toml_codex"
    string ConfigPath,
    string DetectHintDir,
    string DescriptionRu,
    string CliSnippet
);

public sealed record HarnessStatus(
    HarnessDescriptor Harness,
    bool IsDetected,
    bool IsConnected,
    string StatusText
);

public sealed record ModelHarnessDescriptor(
    string Id,
    string Name,
    string Format,        // "json_pi_models" | "json_opencode" | "yaml_aider" | "yaml_continue" | "yaml_goose"
    string ConfigPath,
    string DetectHintDir,
    string DescriptionRu,
    string InstallHint
);

public sealed record ModelHarnessStatus(
    ModelHarnessDescriptor Harness,
    bool IsDetected,
    bool IsConnected,
    string StatusText
);

public sealed record ModelHarnessGuide(
    string HarnessId,
    string HarnessName,
    string ConfigPath,
    string LaunchCommand,
    int RecommendedContextTokens,
    string NextStepsRu,
    string HardwareAdviceRu
);

/// <summary>
/// Manages two power-user agent workflows:
/// 1) Local Coding Subagent: 1-click MCP integration into Top-5 coding harnesses
///    (Claude Code, Cursor, OpenAI Codex CLI, Windsurf, VS Code + Antigravity / Claude Desktop)
///    and Delegation Playbook / CLI script generation for frontier models.
/// 2) Engine-Only Mode: clean local OpenAI/Anthropic API connection snippets for any external harness.
/// </summary>
public static class AgentHarnessService
{
    public const string ServerKeyJson = "brazhnichenko-hub";
    public const string ServerKeyToml = "brazhnichenko_hub";

    public static string ResolveMcpExePath()
    {
        string exeName = OperatingSystem.IsWindows() ? "LocalAIHub.Mcp.exe" : "LocalAIHub.Mcp";
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LocalAIHub", exeName),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalAIHub", "app", exeName),
            Path.Combine(HubConfig.LlmRoot, exeName)
        ];
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return candidates[0];
    }

    public static IReadOnlyList<HarnessDescriptor> GetSupportedHarnesses(string? mcpExeOverride = null)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string mcpExe = string.IsNullOrWhiteSpace(mcpExeOverride) ? ResolveMcpExePath() : mcpExeOverride.Trim();

        string vsCodeUserDir = OperatingSystem.IsWindows()
            ? Path.Combine(appData, "Code", "User")
            : OperatingSystem.IsMacOS()
                ? Path.Combine(home, "Library", "Application Support", "Code", "User")
                : Path.Combine(home, ".config", "Code", "User");

        string claudeDesktopDir = OperatingSystem.IsWindows()
            ? Path.Combine(appData, "Claude")
            : OperatingSystem.IsMacOS()
                ? Path.Combine(home, "Library", "Application Support", "Claude")
                : Path.Combine(home, ".config", "Claude");

        return
        [
            new HarnessDescriptor(
                Id: "claude_code",
                Name: "Claude Code",
                Category: "top5",
                Format: "json_mcpServers",
                ConfigPath: Path.Combine(home, ".claude.json"),
                DetectHintDir: Path.Combine(home, ".claude"),
                DescriptionRu: "CLI-агент Anthropic (Opus / Sonnet) — ~/.claude.json",
                CliSnippet: $"claude mcp add {ServerKeyJson} -- \"{mcpExe}\""
            ),
            new HarnessDescriptor(
                Id: "cursor",
                Name: "Cursor",
                Category: "top5",
                Format: "json_mcpServers",
                ConfigPath: Path.Combine(home, ".cursor", "mcp.json"),
                DetectHintDir: Path.Combine(home, ".cursor"),
                DescriptionRu: "AI IDE Cursor (Composer / Agent) — ~/.cursor/mcp.json",
                CliSnippet: BuildSingleServerJsonSnippet("mcpServers", mcpExe, includeTypeStdio: false)
            ),
            new HarnessDescriptor(
                Id: "codex_cli",
                Name: "OpenAI Codex CLI",
                Category: "top5",
                Format: "toml_codex",
                ConfigPath: Path.Combine(home, ".codex", "config.toml"),
                DetectHintDir: Path.Combine(home, ".codex"),
                DescriptionRu: "Агент OpenAI Codex — ~/.codex/config.toml",
                CliSnippet: BuildCodexTomlBlock(mcpExe)
            ),
            new HarnessDescriptor(
                Id: "windsurf",
                Name: "Windsurf",
                Category: "top5",
                Format: "json_mcpServers",
                ConfigPath: Path.Combine(home, ".codeium", "windsurf", "mcp_config.json"),
                DetectHintDir: Path.Combine(home, ".codeium", "windsurf"),
                DescriptionRu: "IDE Windsurf (Cascade) — ~/.codeium/windsurf/mcp_config.json",
                CliSnippet: BuildSingleServerJsonSnippet("mcpServers", mcpExe, includeTypeStdio: false)
            ),
            new HarnessDescriptor(
                Id: "vscode",
                Name: "VS Code (Copilot)",
                Category: "top5",
                Format: "json_vscode_servers",
                ConfigPath: Path.Combine(vsCodeUserDir, "mcp.json"),
                DetectHintDir: vsCodeUserDir,
                DescriptionRu: "VS Code Agent Mode / GitHub Copilot — User/mcp.json",
                CliSnippet: BuildSingleServerJsonSnippet("servers", mcpExe, includeTypeStdio: true)
            ),
            new HarnessDescriptor(
                Id: "antigravity",
                Name: "Antigravity",
                Category: "bonus",
                Format: "json_mcpServers",
                ConfigPath: ResolveAntigravityMcpConfigPath(home),
                DetectHintDir: Path.GetDirectoryName(ResolveAntigravityMcpConfigPath(home)) ?? Path.Combine(home, ".gemini", "config"),
                DescriptionRu: "Google Antigravity (2.0 / IDE) — ~/.gemini/config/mcp_config.json",
                CliSnippet: BuildSingleServerJsonSnippet("mcpServers", mcpExe, includeTypeStdio: false)
            ),
            new HarnessDescriptor(
                Id: "claude_desktop",
                Name: "Claude Desktop",
                Category: "bonus",
                Format: "json_mcpServers",
                ConfigPath: Path.Combine(claudeDesktopDir, "claude_desktop_config.json"),
                DetectHintDir: claudeDesktopDir,
                DescriptionRu: "Настольный клиент Claude — claude_desktop_config.json",
                CliSnippet: BuildSingleServerJsonSnippet("mcpServers", mcpExe, includeTypeStdio: false)
            ),
            new HarnessDescriptor(
                Id: "freehand",
                Name: "FreeHand (Microsoft)",
                Category: "bonus",
                Format: "json_freehand_mcp",
                ConfigPath: Path.Combine(home, ".freehand", "config.json"),
                DetectHintDir: Path.Combine(home, ".freehand"),
                DescriptionRu: "Минималистичный агент Microsoft (1 bash + свой контекст) — ~/.freehand/config.json (Linux / macOS / WSL2)",
                CliSnippet: $"freehand mcp add {ServerKeyJson} -- \"{(OperatingSystem.IsWindows() ? ConvertWindowsPathToWslPath(mcpExe) : mcpExe)}\""
            )
        ];
    }

    public static string ConvertWindowsPathToWslPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        string trimmed = path.Trim();
        if (trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
        {
            char drive = char.ToLowerInvariant(trimmed[0]);
            string rest = trimmed[2..].Replace('\\', '/');
            return $"/mnt/{drive}{rest}";
        }
        return trimmed;
    }

    private static string? TryFindWslFreeHandConfigPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            foreach (string distro in new[] { "Ubuntu", "Ubuntu-24.04", "Ubuntu-22.04", "Debian" })
            {
                string homeRoot = $@"\\wsl.localhost\{distro}\home";
                if (!Directory.Exists(homeRoot)) continue;
                foreach (string userDir in Directory.EnumerateDirectories(homeRoot))
                {
                    string fhDir = Path.Combine(userDir, ".freehand");
                    if (Directory.Exists(fhDir))
                        return Path.Combine(fhDir, "config.json");
                }
            }
        }
        catch { }
        return null;
    }

    private static string ResolveMcpJsonRootKey(string format) => format switch
    {
        "json_vscode_servers" => "servers",
        "json_freehand_mcp" => "mcp_servers",
        _ => "mcpServers"
    };

    public static IReadOnlyList<HarnessStatus> GetHarnessStatuses(string? mcpExeOverride = null)
    {
        var list = new List<HarnessStatus>();
        foreach (var h in GetSupportedHarnesses(mcpExeOverride))
        {
            bool detected = File.Exists(h.ConfigPath) || Directory.Exists(h.DetectHintDir);
            bool connected = IsHarnessConnected(h, h.ConfigPath);
            string status = connected
                ? "● ПОДКЛЮЧЕНО"
                : detected
                    ? "○ Найден · готов к подключению"
                    : "○ Не установлен (создаст конфиг)";
            list.Add(new HarnessStatus(h, detected, connected, status));
        }
        return list;
    }

    public static bool IsHarnessConnected(HarnessDescriptor h, string configPath)
    {
        try
        {
            string? raw = HubConfig.ReadAllTextShared(configPath);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            if (h.Format == "toml_codex")
            {
                return Regex.IsMatch(raw, @"^\s*\[mcp_servers\.(?:brazhnichenko_hub|""brazhnichenko-hub"")\]", RegexOptions.Multiline);
            }

            var node = JsonNode.Parse(raw) as JsonObject;
            string rootKey = ResolveMcpJsonRootKey(h.Format);
            if (node?[rootKey] is JsonObject servers)
            {
                return servers.ContainsKey(ServerKeyJson) || servers.ContainsKey("local-ai-hub");
            }
        }
        catch { }
        return false;
    }

    public static (bool Success, string Message) ConnectHarnessMcp(
        string harnessId,
        string? overrideConfigPath = null,
        string? overrideMcpExe = null)
    {
        var h = GetSupportedHarnesses(overrideMcpExe)
            .FirstOrDefault(x => x.Id.Equals(harnessId, StringComparison.OrdinalIgnoreCase));
        if (h is null)
            return (false, $"Неизвестный harness: {harnessId}");

        string configPath = string.IsNullOrWhiteSpace(overrideConfigPath) ? h.ConfigPath : overrideConfigPath;
        string mcpExe = string.IsNullOrWhiteSpace(overrideMcpExe) ? ResolveMcpExePath() : overrideMcpExe.Trim();

        try
        {
            if (h.Format == "toml_codex")
            {
                ConnectCodexToml(configPath, mcpExe);
            }
            else
            {
                string rootKey = ResolveMcpJsonRootKey(h.Format);
                bool includeType = h.Format == "json_vscode_servers";
                ConnectJsonMcp(configPath, rootKey, mcpExe, includeType);

                // Keep legacy Antigravity 1.x mcp_config.json in sync alongside Antigravity 2.0 ~/.gemini/config/mcp_config.json
                if (string.IsNullOrWhiteSpace(overrideConfigPath) && h.Id.Equals("antigravity", StringComparison.OrdinalIgnoreCase))
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string legacyPath = Path.Combine(home, ".gemini", "antigravity", "mcp_config.json");
                    if (!legacyPath.Equals(configPath, StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(Path.GetDirectoryName(legacyPath)))
                    {
                        try { ConnectJsonMcp(legacyPath, rootKey, mcpExe, includeType); } catch { }
                    }
                }

                // On Windows, also sync FreeHand's WSL2 ~/.freehand/config.json with the /mnt/<drive>/... MCP path
                if (string.IsNullOrWhiteSpace(overrideConfigPath) && h.Id.Equals("freehand", StringComparison.OrdinalIgnoreCase))
                {
                    string? wslCfg = TryFindWslFreeHandConfigPath();
                    if (!string.IsNullOrWhiteSpace(wslCfg))
                    {
                        try
                        {
                            ConnectJsonMcp(wslCfg, rootKey, ConvertWindowsPathToWslPath(mcpExe), includeTypeStdio: false);
                            return (true, $"{h.Name}: MCP подключён → {configPath} и WSL2 ({wslCfg})");
                        }
                        catch { }
                    }
                }
            }
            return (true, $"{h.Name}: MCP подключён → {configPath}");
        }
        catch (Exception ex)
        {
            return (false, $"{h.Name}: ошибка записи конфига — {ex.Message}");
        }
    }

    public static (bool Success, string Message) DisconnectHarnessMcp(
        string harnessId,
        string? overrideConfigPath = null)
    {
        var h = GetSupportedHarnesses()
            .FirstOrDefault(x => x.Id.Equals(harnessId, StringComparison.OrdinalIgnoreCase));
        if (h is null)
            return (false, $"Неизвестный harness: {harnessId}");

        string configPath = string.IsNullOrWhiteSpace(overrideConfigPath) ? h.ConfigPath : overrideConfigPath;
        if (!File.Exists(configPath))
            return (true, $"{h.Name}: конфиг не найден (уже отключён).");

        try
        {
            if (h.Format == "toml_codex")
            {
                string raw = HubConfig.ReadAllTextShared(configPath) ?? "";
                string cleaned = RemoveCodexTomlBlock(raw);
                HubConfig.AtomicWriteText(configPath, cleaned);
            }
            else
            {
                string raw = HubConfig.ReadAllTextShared(configPath) ?? "{}";
                var root = JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
                string rootKey = ResolveMcpJsonRootKey(h.Format);
                if (root[rootKey] is JsonObject servers)
                {
                    servers.Remove(ServerKeyJson);
                    servers.Remove("local-ai-hub");
                }
                HubConfig.AtomicWriteText(configPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

                if (string.IsNullOrWhiteSpace(overrideConfigPath) && h.Id.Equals("freehand", StringComparison.OrdinalIgnoreCase))
                {
                    string? wslCfg = TryFindWslFreeHandConfigPath();
                    if (!string.IsNullOrWhiteSpace(wslCfg) && File.Exists(wslCfg))
                    {
                        try
                        {
                            var wslRoot = JsonNode.Parse(HubConfig.ReadAllTextShared(wslCfg) ?? "{}") as JsonObject ?? new JsonObject();
                            if (wslRoot[rootKey] is JsonObject wslServers)
                            {
                                wslServers.Remove(ServerKeyJson);
                                wslServers.Remove("local-ai-hub");
                            }
                            HubConfig.AtomicWriteText(wslCfg, wslRoot.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                        }
                        catch { }
                    }
                }
            }
            return (true, $"{h.Name}: MCP отключён.");
        }
        catch (Exception ex)
        {
            return (false, $"{h.Name}: ошибка отключения — {ex.Message}");
        }
    }

    /// <summary>
    /// Resolves Antigravity's global MCP config path: Antigravity 2.0 uses ~/.gemini/config/mcp_config.json
    /// (preferred whenever ~/.gemini/config exists or on clean installs), while Antigravity 1.x used
    /// ~/.gemini/antigravity/mcp_config.json.
    /// </summary>
    public static string ResolveAntigravityMcpConfigPath(string? homeOverride = null)
    {
        string home = string.IsNullOrWhiteSpace(homeOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : homeOverride;
        string v2Dir = Path.Combine(home, ".gemini", "config");
        string legacyDir = Path.Combine(home, ".gemini", "antigravity");
        if (Directory.Exists(v2Dir) || !Directory.Exists(legacyDir))
            return Path.Combine(v2Dir, "mcp_config.json");
        return Path.Combine(legacyDir, "mcp_config.json");
    }

    private static void ConnectJsonMcp(string configPath, string rootKey, string mcpExe, bool includeTypeStdio)
    {
        JsonObject root;
        string? existing = HubConfig.ReadAllTextShared(configPath);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            root = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        if (root[rootKey] is not JsonObject servers)
        {
            servers = new JsonObject();
            root[rootKey] = servers;
        }

        var entry = new JsonObject();
        if (includeTypeStdio) entry["type"] = "stdio";
        entry["command"] = mcpExe;
        entry["args"] = new JsonArray();
        servers[ServerKeyJson] = entry;

        HubConfig.AtomicWriteText(configPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void ConnectCodexToml(string configPath, string mcpExe)
    {
        string raw = HubConfig.ReadAllTextShared(configPath) ?? "";
        string cleaned = RemoveCodexTomlBlock(raw).TrimEnd();
        string block = BuildCodexTomlBlock(mcpExe);
        string updated = string.IsNullOrEmpty(cleaned)
            ? block + "\n"
            : cleaned + "\n\n" + block + "\n";
        HubConfig.AtomicWriteText(configPath, updated);
    }

    private static string BuildCodexTomlBlock(string mcpExe)
    {
        string escapedPath = mcpExe.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"""
            # Brazhnichenko Hub Local AI MCP (21 tools + delegate_to_local_llm)
            [mcp_servers.{ServerKeyToml}]
            command = "{escapedPath}"
            args = []
            """;
    }

    private static string RemoveCodexTomlBlock(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        // Remove optional comment + [mcp_servers.brazhnichenko_hub] section up to the next [section] header or EOF
        string pattern = @"(?ms)^[ \t]*(?:#[^\r\n]*Brazhnichenko Hub[^\r\n]*\r?\n)?\[mcp_servers\.(?:brazhnichenko_hub|""brazhnichenko-hub"")\][^\r\n]*\r?\n(?:(?!\[)[^\r\n]*\r?\n?)*";
        return Regex.Replace(raw, pattern, "").TrimEnd() + "\n";
    }

    private static string BuildSingleServerJsonSnippet(string rootKey, string mcpExe, bool includeTypeStdio)
    {
        var entry = new JsonObject();
        if (includeTypeStdio) entry["type"] = "stdio";
        entry["command"] = mcpExe;
        entry["args"] = new JsonArray();
        var root = new JsonObject
        {
            [rootKey] = new JsonObject { [ServerKeyJson] = entry }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    // ==================== SCENARIO 1: DELEGATION PLAYBOOK & CLI SCRIPT ====================

    public static string BuildDelegationPlaybookMarkdown(
        string activeModelFile,
        string engineLabel,
        int port,
        string? mcpExePath = null)
    {
        string friendlyModel = string.IsNullOrWhiteSpace(activeModelFile)
            ? "Локальная модель (авто)"
            : AiServiceManager.FriendlyLlmName(activeModelFile);
        string modelId = string.IsNullOrWhiteSpace(activeModelFile)
            ? "local-model"
            : Path.GetFileNameWithoutExtension(activeModelFile);

        return $$"""
            # Протокол делегирования локальному AI-субагенту (Brazhnichenko Hub)

            У тебя подключён бесплатный ($0/токен) и приватный локальный AI-субагент через MCP-сервер **`{{ServerKeyJson}}`**
            (активная модель: **{{friendlyModel}}**, движок: **{{engineLabel}}**, локальный API: `http://127.0.0.1:{{port}}/v1`).

            ## Когда ОБЯЗАТЕЛЬНО делегировать задачи локальной модели
            Используй локальную модель как быстрого исполнителя рутины, чтобы экономить контекст и квоту основной модели:
            1. **Юнит-тесты и моки (`task_type="tests"`):** генерация xUnit / pytest / Jest тестов по готовой сигнатуре и коду функции.
            2. **Шаблонный код и рефакторинг (`task_type="refactor"`):** DTO/records, мапперы, парсеры, миграция однотипных файлов.
            3. **Саммари больших файлов и логов (`task_type="summarize"`):** сжать большой лог, diff, спецификацию или README в короткую выжимку перед тем, как анализировать их в главном контексте.
            4. **Первый проход код-ревью (`task_type="code_review"`):** быстрый поиск очевидных багов, null-проверок и edge-cases.
            5. **Документация, переводы, коммиты (`task_type="translate"` / `"draft"`):** docstrings, CHANGELOG, перевод UI-строк, release notes.
            6. **Приватные / NDA-данные (`task_type="extract"`):** разбор чувствительных локальных текстов без отправки в облако.

            ## Когда НЕ делегировать (оставляй в большой модели)
            - Сложное архитектурное проектирование на 5+ связанных модулей.
            - Финальная проверка безопасности, криптографии и прав доступа.
            - Принятие продуктовых решений при неоднозначных требованиях.

            ## Как вызывать локальную модель через MCP (`{{ServerKeyJson}}`)
            1. *(Опционально)* Проверь статус и доступные модели:
               `get_engine_connection_info()`
            2. Делегируй задачу одной командой (движок поднимется автоматически при `auto_start: true`):
               ```json
               {
                 "tool": "delegate_to_local_llm",
                 "arguments": {
                   "task_type": "tests",
                   "prompt": "Напиши исчерпывающие юнит-тесты (happy path + edge cases) для класса ниже. Верни только код.",
                   "context": "<вставь сюда исходный код файла или diff>",
                   "temperature": 0.2,
                   "max_tokens": 2048,
                   "auto_start": true
                 }
               }
               ```
            3. **Правило верификации:** всегда кратко просматривай ответ `delegate_to_local_llm` и прогоняй компиляцию/тесты перед тем, как сдавать результат пользователю.

            ## Запасной вариант (без MCP, через локальный HTTP API)
            Если MCP недоступен в текущей сессии, можно вызывать локальный OpenAI-совместимый API напрямую:
            - Endpoint: `POST http://127.0.0.1:{{port}}/v1/chat/completions`
            - Model: `{{modelId}}`
            - Или через прилагаемый CLI-скрипт: `python local-subagent.py --task tests --file path/to/file.cs "Напиши тесты"`
            """;
    }

    public static string BuildDelegationPythonScript(int port, string activeModelFile)
    {
        string modelId = string.IsNullOrWhiteSpace(activeModelFile)
            ? "local-model"
            : Path.GetFileNameWithoutExtension(activeModelFile);

        return $$"""
            #!/usr/bin/env python3
            '''Zero-dependency CLI helper for frontier coding agents to delegate subtasks
            to the local LLM running in Brazhnichenko Hub (llama.cpp / Strata MoE Engine).

            Usage examples:
              python local-subagent.py --task tests --file Services/Foo.cs "Write xUnit tests"
              python local-subagent.py --task summarize --file build.log "List root-cause errors"
              python local-subagent.py --task refactor --file app.js --json "Remove inline onclick"
            '''
            import argparse
            import json
            import re
            import sys
            import time
            import urllib.request
            import urllib.error

            DEFAULT_BASE_URL = "http://127.0.0.1:{{port}}/v1"
            DEFAULT_MODEL = "{{modelId}}"

            TASK_SYSTEM_PROMPTS = {
                "tests": "You are a senior test engineer. Write clean, idiomatic, self-contained unit tests covering happy path and edge cases. Return concise code without fluff.",
                "refactor": "You are a pragmatic refactoring assistant. Preserve exact behavior, improve clarity and safety, and output clean drop-in code.",
                "code_review": "You are a strict code reviewer. List only concrete bugs, race conditions, security flaws, or missing edge cases with line references.",
                "summarize": "Compress the provided file/log into concise, structured bullet points preserving exact error messages, file names, and numbers.",
                "extract": "Extract the requested structured facts accurately. Output clean JSON or Markdown bullets without inventing missing fields.",
                "translate": "Translate accurately while preserving code identifiers, technical terminology, and Markdown formatting.",
                "draft": "Draft concise, publication-ready technical text (docs, release notes, commit messages) in the requested language.",
                "general": "You are a fast local coding subagent. Follow instructions strictly, be concise, and return directly usable output."
            }

            def strip_think(text: str):
                m = re.search(r"<think>([\s\S]*?)</think>", text, flags=re.IGNORECASE)
                if not m:
                    return text.strip(), ""
                reasoning = m.group(1).strip()
                clean = re.sub(r"<think>[\s\S]*?</think>", "", text, flags=re.IGNORECASE).strip()
                return clean, reasoning

            def main():
                p = argparse.ArgumentParser(description="Delegate a subtask to Brazhnichenko Hub local LLM")
                p.add_argument("prompt", help="Task instruction for the local model")
                p.add_argument("--task", choices=list(TASK_SYSTEM_PROMPTS.keys()), default="general")
                p.add_argument("--file", action="append", default=[], help="Attach local file(s) as context (repeatable)")
                p.add_argument("--system", default="", help="Optional custom system prompt override")
                p.add_argument("--base-url", default=DEFAULT_BASE_URL)
                p.add_argument("--model", default=DEFAULT_MODEL)
                p.add_argument("--temp", type=float, default=0.2)
                p.add_argument("--max-tokens", type=int, default=2048)
                p.add_argument("--json", action="store_true", help="Emit machine-readable JSON output")
                args = p.parse_args()

                ctx_parts = []
                for path in args.file:
                    with open(path, "r", encoding="utf-8", errors="replace") as f:
                        content = f.read()
                    ctx_parts.append(f"### FILE: {path}\n```\n{content}\n```")

                user_msg = args.prompt if not ctx_parts else f"{args.prompt}\n\n" + "\n\n".join(ctx_parts)
                sys_msg = args.system.strip() or TASK_SYSTEM_PROMPTS[args.task]

                payload = {
                    "model": args.model,
                    "messages": [
                        {"role": "system", "content": sys_msg},
                        {"role": "user", "content": user_msg},
                    ],
                    "temperature": args.temp,
                    "max_tokens": args.max_tokens,
                    "stream": False,
                }

                req = urllib.request.Request(
                    f"{args.base_url.rstrip('/')}/chat/completions",
                    data=json.dumps(payload).encode("utf-8"),
                    headers={"Content-Type": "application/json", "Authorization": "Bearer local-hub"},
                    method="POST",
                )

                t0 = time.perf_counter()
                try:
                    with urllib.request.urlopen(req, timeout=300) as resp:
                        data = json.loads(resp.read().decode("utf-8"))
                except urllib.error.URLError as ex:
                    sys.stderr.write(f"ERROR: Cannot reach Brazhnichenko Hub local LLM at {args.base_url}: {ex}\n")
                    sys.exit(2)

                elapsed = max(0.01, time.perf_counter() - t0)
                choice = data["choices"][0]["message"]
                raw_content = choice.get("content") or ""
                reasoning = choice.get("reasoning_content") or ""
                reply, tag_think = strip_think(raw_content)
                if tag_think and not reasoning:
                    reasoning = tag_think
                usage = data.get("usage") or {}
                comp_toks = usage.get("completion_tokens") or 0
                tps = round(comp_toks / elapsed, 1) if comp_toks else 0.0

                if args.json:
                    print(json.dumps({
                        "ok": True,
                        "model": data.get("model", args.model),
                        "reply": reply,
                        "reasoning": reasoning,
                        "completion_tokens": comp_toks,
                        "tok_per_sec": tps,
                        "elapsed_sec": round(elapsed, 2),
                    }, ensure_ascii=False, indent=2))
                else:
                    print(reply)
                    sys.stderr.write(f"\n[local-subagent] {comp_toks} tok · {tps} tok/s · {elapsed:.1f}s\n")

            if __name__ == "__main__":
                main()
            """;
    }

    // ==================== SCENARIO 2: ENGINE-ONLY EXTERNAL HARNESS SNIPPETS ====================

    public static string BuildEngineSnippet(
        string target,
        int port,
        string activeModelFile,
        string engineLabel)
    {
        string modelId = string.IsNullOrWhiteSpace(activeModelFile)
            ? "local-model"
            : Path.GetFileNameWithoutExtension(activeModelFile);
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        string rootUrl = $"http://127.0.0.1:{port}";

        return target.ToLowerInvariant() switch
        {
            "claude_code" => $"""
                # Запуск Claude Code напрямую поверх локального движка ({engineLabel}: {modelId})
                # PowerShell (Windows):
                $env:ANTHROPIC_BASE_URL = "{rootUrl}"
                $env:ANTHROPIC_AUTH_TOKEN = "local-hub"
                $env:ANTHROPIC_API_KEY = "local-hub"
                claude --model "{modelId}"

                # Bash / zsh (macOS / Linux):
                ANTHROPIC_BASE_URL="{rootUrl}" ANTHROPIC_AUTH_TOKEN="local-hub" claude --model "{modelId}"
                """,

            "codex_cli" => $"""
                # ~/.codex/config.toml — подключение локальной модели к OpenAI Codex CLI
                [model_providers.brazhnichenko_hub]
                name = "Brazhnichenko Hub Local ({engineLabel})"
                base_url = "{baseUrl}"
                env_key = "LOCAL_HUB_API_KEY"
                wire_api = "chat"

                [profiles.local]
                model_provider = "brazhnichenko_hub"
                model = "{modelId}"

                # Запуск в терминале (PowerShell):
                # $env:LOCAL_HUB_API_KEY = "local-hub"; codex -p local
                """,

            "freehand" => $$"""
                // Microsoft FreeHand (~/.freehand/config.json — macOS / Linux / Windows WSL2):
                // Установка: curl -LsSf https://raw.githubusercontent.com/microsoft/FreeHand/main/install.sh | sh
                //            (или pip install freehand-ai)
                {
                  "provider": "openai-chat",
                  "api_base": "{{baseUrl}}",
                  "auth": "none",
                  "model": "{{(activeModelFile.EndsWith(".strata", StringComparison.OrdinalIgnoreCase) ? modelId.ToLowerInvariant() : modelId)}}",
                  "reasoning_effort": "low"
                }

                // Быстрый запуск одной командой:
                // freehand --provider openai-chat --api-base {{baseUrl}} --model {{(activeModelFile.EndsWith(".strata", StringComparison.OrdinalIgnoreCase) ? modelId.ToLowerInvariant() : modelId)}} --effort low

                // Подключить 34 MCP-инструмента Хаба в FreeHand:
                // freehand mcp add {{ServerKeyJson}} -- "{{(OperatingSystem.IsWindows() ? ConvertWindowsPathToWslPath(ResolveMcpExePath()) : ResolveMcpExePath())}}"

                // Совет для Windows + WSL2: для доступа к http://127.0.0.1:{{port}} из WSL2
                // добавь в %USERPROFILE%\.wslconfig секцию [wsl2] -> networkingMode=mirrored и выполни wsl --shutdown.
                """,

            "cline_opencode" => $$"""
                // 1) OpenCode (~/.config/opencode/opencode.json):
                {
                  "provider": {
                    "brazhnichenko-hub": {
                      "npm": "@ai-sdk/openai-compatible",
                      "name": "Brazhnichenko Hub ({{engineLabel}})",
                      "options": { "baseURL": "{{baseUrl}}", "apiKey": "local-hub" },
                      "models": { "{{modelId}}": { "name": "{{modelId}}" } }
                    }
                  }
                }

                // 2) Cline / Roo Code / Cursor Custom OpenAI / Continue.dev:
                //    Provider:  OpenAI Compatible
                //    Base URL:  {{baseUrl}}
                //    API Key:   local-hub
                //    Model ID:  {{modelId}}

                // 3) Aider CLI:
                //    aider --openai-api-base {{baseUrl}} --openai-api-key local-hub --model openai/{{modelId}}
                """,

            _ => $$"""
                # Универсальный OpenAI-совместимый локальный API ({{engineLabel}})
                Base URL:  {{baseUrl}}
                Model ID:  {{modelId}}
                API Key:   local-hub
                Anthropic: {{rootUrl}}/v1/messages

                # Проверка в терминале:
                curl {{baseUrl}}/models

                # Python (openai SDK):
                from openai import OpenAI
                client = OpenAI(base_url="{{baseUrl}}", api_key="local-hub")
                res = client.chat.completions.create(
                    model="{{modelId}}",
                    messages=[{"role": "user", "content": "Привет!"}]
                )
                print(res.choices[0].message.content)
                """
        };
    }

    // ==================== SCENARIO 2B: 1-CLICK MODEL PROVIDER CONNECTORS (pi, OpenCode, Aider, Continue, Goose) ====================

    private const string ModelBlockStart = "# >>> brazhnichenko-hub-model-start";
    private const string ModelBlockEnd = "# <<< brazhnichenko-hub-model-end";

    public static IReadOnlyList<ModelHarnessDescriptor> GetSupportedModelHarnesses()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return
        [
            new ModelHarnessDescriptor(
                Id: "pi",
                Name: "pi (Coding Agent)",
                Format: "json_pi_models",
                ConfigPath: Path.Combine(home, ".pi", "agent", "models.json"),
                DetectHintDir: Path.Combine(home, ".pi"),
                DescriptionRu: "Минималистичный опенсорсный CLI-агент (hot-reload через /model) — ~/.pi/agent/models.json",
                InstallHint: "npm i -g @mariozechner/pi-coding-agent"
            ),
            new ModelHarnessDescriptor(
                Id: "opencode",
                Name: "OpenCode",
                Format: "json_opencode",
                ConfigPath: Path.Combine(home, ".config", "opencode", "opencode.json"),
                DetectHintDir: Path.Combine(home, ".config", "opencode"),
                DescriptionRu: "Популярный TUI кодовый агент (@ai-sdk/openai-compatible) — ~/.config/opencode/opencode.json",
                InstallHint: "npm i -g opencode-ai"
            ),
            new ModelHarnessDescriptor(
                Id: "aider",
                Name: "Aider",
                Format: "yaml_aider",
                ConfigPath: Path.Combine(home, ".aider.conf.yml"),
                DetectHintDir: Path.Combine(home, ".aider"),
                DescriptionRu: "Классический git-native CLI-агент для рефакторинга и правок — ~/.aider.conf.yml",
                InstallHint: "pip install aider-chat"
            ),
            new ModelHarnessDescriptor(
                Id: "continue",
                Name: "Continue (VS Code / JetBrains)",
                Format: "yaml_continue",
                ConfigPath: Path.Combine(home, ".continue", "config.yaml"),
                DetectHintDir: Path.Combine(home, ".continue"),
                DescriptionRu: "Опенсорсный AI-ассистент для VS Code и JetBrains — ~/.continue/config.yaml",
                InstallHint: "Установи расширение Continue в VS Code / JetBrains"
            ),
            new ModelHarnessDescriptor(
                Id: "goose",
                Name: "Goose (Block)",
                Format: "yaml_goose",
                ConfigPath: Path.Combine(home, ".config", "goose", "config.yaml"),
                DetectHintDir: Path.Combine(home, ".config", "goose"),
                DescriptionRu: "Автономный локальный агент с инструментами от Block — ~/.config/goose/config.yaml",
                InstallHint: "https://block.github.io/goose"
            ),
            new ModelHarnessDescriptor(
                Id: "freehand",
                Name: "FreeHand (Microsoft)",
                Format: "json_freehand",
                ConfigPath: Path.Combine(home, ".freehand", "config.json"),
                DetectHintDir: Path.Combine(home, ".freehand"),
                DescriptionRu: "Минималистичный агент Microsoft (1 bash + свой контекст; лучше всего на Balanced) — ~/.freehand/config.json",
                InstallHint: "curl -LsSf https://raw.githubusercontent.com/microsoft/FreeHand/main/install.sh | sh  (macOS / Linux / WSL2)"
            )
        ];
    }

    public static IReadOnlyList<ModelHarnessStatus> GetModelHarnessStatuses()
    {
        var list = new List<ModelHarnessStatus>();
        foreach (var h in GetSupportedModelHarnesses())
        {
            bool detected = File.Exists(h.ConfigPath) || Directory.Exists(h.DetectHintDir);
            bool connected = IsModelHarnessConnected(h, h.ConfigPath);
            string status = connected
                ? "● ПОДКЛЮЧЕНО"
                : detected
                    ? "○ Найден · готов"
                    : "○ Создаст конфиг";
            list.Add(new ModelHarnessStatus(h, detected, connected, status));
        }
        return list;
    }

    public static bool IsModelHarnessConnected(ModelHarnessDescriptor h, string? configPathOverride = null)
    {
        string path = string.IsNullOrWhiteSpace(configPathOverride) ? h.ConfigPath : configPathOverride;
        if (!File.Exists(path)) return false;
        try
        {
            string raw = File.ReadAllText(path, Encoding.UTF8);
            if (h.Format == "json_pi_models")
            {
                var root = JsonNode.Parse(raw) as JsonObject;
                return root?["providers"] is JsonObject providers && providers.ContainsKey(ServerKeyJson);
            }
            if (h.Format == "json_opencode")
            {
                var root = JsonNode.Parse(raw) as JsonObject;
                return root?["provider"] is JsonObject providers && providers.ContainsKey(ServerKeyJson);
            }
            if (h.Format == "json_freehand")
            {
                var root = JsonNode.Parse(raw) as JsonObject;
                if (root?["connections"] is JsonObject conns && conns.ContainsKey(ServerKeyJson))
                    return true;
                return string.Equals(root?["active_connection"]?.GetValue<string>(), ServerKeyJson, StringComparison.OrdinalIgnoreCase);
            }
            return raw.Contains(ModelBlockStart, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public static int ComputeRecommendedHarnessContext(
        HardwareProfile? hw,
        string? activeModelFile,
        int? liveEngineMaxContext = null)
    {
        int configured = HubConfig.Current.LlmCtxSize;
        if (configured >= 8192) return Math.Clamp(configured, 8192, 1_048_576);

        if (liveEngineMaxContext is >= 8192)
            return Math.Clamp(liveEngineMaxContext.Value, 8192, 1_048_576);

        double vram = hw?.DetectedVramGB ?? 12;
        double ram = hw?.DetectedRamGB ?? 16;
        string lower = (activeModelFile ?? "").ToLowerInvariant();
        bool isQwen4 = lower.Contains("qwen4");
        bool isStrataFile = lower.EndsWith(".strata");
        bool isMoe = isQwen4 || lower.Contains("a3b") || lower.Contains("a4b") || lower.Contains("moe") || lower.Contains("inkling") || lower.Contains("strata");

        // Qwen4 uses GatedDeltaNet + Qwen Sparse Attention (~10.5 MB / 1K KV in int8; Strata grows KV elastically up to 1M)
        if (isQwen4)
        {
            if (isStrataFile)
            {
                if (vram >= 24 || (hw?.IsAppleSilicon == true && ram >= 32)) return 262144;
                if (vram >= 12) return 131072;
                return 65536;
            }
            if (vram >= 24 || (hw?.IsAppleSilicon == true && ram >= 32)) return 131072;
            if (vram >= 16) return 65536;
            if (vram >= 12) return 32768;
            return 16384;
        }

        if (vram >= 24 || (hw?.IsAppleSilicon == true && ram >= 48)) return 65536;
        if (vram >= 16) return isMoe ? 32768 : 32768;
        if (vram >= 12) return 24576;
        return 16384;
    }

    public static (bool Ok, string Message) ConnectModelHarness(
        string harnessId,
        int port,
        string activeModelFile,
        int contextTokens = 32768,
        string? overrideConfigPath = null)
    {
        var harness = GetSupportedModelHarnesses().FirstOrDefault(h => h.Id.Equals(harnessId, StringComparison.OrdinalIgnoreCase));
        if (harness is null)
            return (false, $"Неизвестный харнесс: {harnessId}");

        string configPath = string.IsNullOrWhiteSpace(overrideConfigPath) ? harness.ConfigPath : overrideConfigPath;
        string modelId = string.IsNullOrWhiteSpace(activeModelFile)
            ? "local-model"
            : Path.GetFileNameWithoutExtension(activeModelFile);
        string friendlyName = string.IsNullOrWhiteSpace(activeModelFile)
            ? "Brazhnichenko Hub Local"
            : AiServiceManager.FriendlyLlmName(activeModelFile);
        string baseUrl = $"http://127.0.0.1:{port}/v1";
        string rootUrl = $"http://127.0.0.1:{port}";
        int ctx = Math.Clamp(contextTokens > 0 ? contextTokens : 32768, 4096, 1_048_576);
        int maxOut = ctx >= 131072 ? 32768 : (ctx >= 65536 ? 16384 : Math.Min(8192, ctx / 2));
        bool isReasoning = modelId.Contains("qwen", StringComparison.OrdinalIgnoreCase)
            || modelId.Contains("deepseek", StringComparison.OrdinalIgnoreCase)
            || modelId.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase)
            || modelId.Contains("inkling", StringComparison.OrdinalIgnoreCase);

        try
        {
            string? dir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (harness.Format == "json_pi_models")
            {
                var root = ReadOrCreateJsonObject(configPath);
                if (!root.ContainsKey("$schema"))
                    root["$schema"] = "https://pi.dev/schemas/models.schema.json";
                if (root["providers"] is not JsonObject providers)
                {
                    providers = new JsonObject();
                    root["providers"] = providers;
                }

                providers[ServerKeyJson] = new JsonObject
                {
                    ["name"] = "Brazhnichenko Hub (Local)",
                    ["baseUrl"] = baseUrl,
                    ["api"] = "openai-completions",
                    ["apiKey"] = "local-hub",
                    // Matches Strata's verified pi harness config: avoids role="developer" and prevents pi
                    // from overriding server-side effort/budget (critical for Qwen 4 Compact stability).
                    ["compat"] = new JsonObject
                    {
                        ["supportsDeveloperRole"] = false,
                        ["supportsReasoningEffort"] = false
                    },
                    ["models"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["id"] = modelId,
                            ["name"] = friendlyName,
                            ["contextWindow"] = ctx,
                            ["maxTokens"] = maxOut,
                            ["reasoning"] = isReasoning,
                            ["input"] = new JsonArray { "text" },
                            ["cost"] = new JsonObject
                            {
                                ["input"] = 0,
                                ["output"] = 0,
                                ["cacheRead"] = 0,
                                ["cacheWrite"] = 0
                            }
                        }
                    }
                };
                WriteJsonAtomic(configPath, root);
            }
            else if (harness.Format == "json_opencode")
            {
                var root = ReadOrCreateJsonObject(configPath);
                if (!root.ContainsKey("$schema"))
                    root["$schema"] = "https://opencode.ai/config.json";
                if (root["provider"] is not JsonObject providers)
                {
                    providers = new JsonObject();
                    root["provider"] = providers;
                }

                var modelObj = new JsonObject
                {
                    ["name"] = friendlyName,
                    ["limit"] = new JsonObject
                    {
                        ["context"] = ctx,
                        ["output"] = maxOut
                    }
                };
                // Let the local server (Strata / llama.cpp DRY) control anti-loop & official model-card sampling
                // without stacking client-side presence/frequency penalties that cause synonym-soup on Qwen 4 Thinking.

                providers[ServerKeyJson] = new JsonObject
                {
                    ["name"] = "Brazhnichenko Hub (Local)",
                    ["npm"] = "@ai-sdk/openai-compatible",
                    ["options"] = new JsonObject
                    {
                        ["baseURL"] = baseUrl,
                        ["apiKey"] = "local-hub"
                    },
                    ["models"] = new JsonObject
                    {
                        [modelId] = modelObj
                    }
                };
                root["model"] = $"{ServerKeyJson}/{modelId}";
                WriteJsonAtomic(configPath, root);
            }
            else if (harness.Format == "yaml_aider")
            {
                string existing = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : "";
                string stripped = RemoveMarkedBlock(existing, ModelBlockStart, ModelBlockEnd);
                string block = $"""
                    {ModelBlockStart}
                    model: openai/{modelId}
                    openai-api-base: {baseUrl}
                    openai-api-key: local-hub
                    {ModelBlockEnd}
                    """;
                string updated = string.IsNullOrWhiteSpace(stripped)
                    ? block + Environment.NewLine
                    : stripped.TrimEnd() + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
                WriteTextAtomic(configPath, updated);
            }
            else if (harness.Format == "yaml_continue")
            {
                string existing = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : "";
                string stripped = RemoveMarkedBlock(existing, ModelBlockStart, ModelBlockEnd);
                string safeName = friendlyName.Replace("\"", "'");
                string modelEntry = $"""
                    {ModelBlockStart}
                      - name: "Brazhnichenko Hub ({safeName})"
                        provider: openai
                        model: "{modelId}"
                        apiBase: "{baseUrl}"
                        apiKey: "local-hub"
                        roles:
                          - chat
                          - edit
                          - apply
                    {ModelBlockEnd}
                    """;
                string updated;
                if (string.IsNullOrWhiteSpace(stripped))
                {
                    updated = $"""
                        name: Brazhnichenko Hub Local
                        version: 0.0.1
                        schema: v1
                        models:
                        {modelEntry}
                        """ + Environment.NewLine;
                }
                else if (Regex.IsMatch(stripped, @"(?m)^models:\s*$"))
                {
                    updated = Regex.Replace(stripped, @"(?m)^(models:\s*)$", $"$1{Environment.NewLine}{modelEntry}", RegexOptions.None) + Environment.NewLine;
                }
                else
                {
                    updated = stripped.TrimEnd() + Environment.NewLine + "models:" + Environment.NewLine + modelEntry + Environment.NewLine;
                }
                WriteTextAtomic(configPath, updated);
            }
            else if (harness.Format == "yaml_goose")
            {
                string existing = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : "";
                string stripped = RemoveMarkedBlock(existing, ModelBlockStart, ModelBlockEnd);
                // Avoid duplicate YAML keys if user previously configured another provider at top level
                stripped = Regex.Replace(stripped, @"(?m)^(GOOSE_PROVIDER|GOOSE_MODEL|OPENAI_HOST|OPENAI_BASE_PATH|OPENAI_API_KEY|GOOSE_CONTEXT_LIMIT)\s*:.*(?:\r?\n)?", "");
                string block = $"""
                    {ModelBlockStart}
                    GOOSE_PROVIDER: openai
                    GOOSE_MODEL: {modelId}
                    OPENAI_HOST: {rootUrl}
                    OPENAI_BASE_PATH: v1/chat/completions
                    OPENAI_API_KEY: local-hub
                    GOOSE_CONTEXT_LIMIT: {ctx}
                    {ModelBlockEnd}
                    """;
                string updated = string.IsNullOrWhiteSpace(stripped)
                    ? block + Environment.NewLine
                    : stripped.TrimEnd() + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
                WriteTextAtomic(configPath, updated);
            }
            else if (harness.Format == "json_freehand")
            {
                string fhModelId = activeModelFile.EndsWith(".strata", StringComparison.OrdinalIgnoreCase)
                    ? modelId.ToLowerInvariant()
                    : modelId;
                WriteFreeHandModelConfig(configPath, baseUrl, fhModelId, isReasoning);

                // On Windows, also sync WSL2 ~/.freehand/config.json if FreeHand is installed in WSL2
                if (string.IsNullOrWhiteSpace(overrideConfigPath))
                {
                    string? wslCfg = TryFindWslFreeHandConfigPath();
                    if (!string.IsNullOrWhiteSpace(wslCfg))
                    {
                        try
                        {
                            WriteFreeHandModelConfig(wslCfg, baseUrl, fhModelId, isReasoning);
                            return (true, $"Модель {fhModelId} подключена к {harness.Name} ({configPath} и WSL2 {wslCfg})");
                        }
                        catch { }
                    }
                }
            }

            return (true, $"Модель {modelId} подключена к {harness.Name} ({configPath})");
        }
        catch (Exception ex)
        {
            return (false, $"Ошибка подключения {harness.Name}: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) DisconnectModelHarness(string harnessId, string? overrideConfigPath = null)
    {
        var harness = GetSupportedModelHarnesses().FirstOrDefault(h => h.Id.Equals(harnessId, StringComparison.OrdinalIgnoreCase));
        if (harness is null)
            return (false, $"Неизвестный харнесс: {harnessId}");

        string configPath = string.IsNullOrWhiteSpace(overrideConfigPath) ? harness.ConfigPath : overrideConfigPath;
        if (!File.Exists(configPath))
            return (true, $"{harness.Name}: конфиг не найден, отключать нечего.");

        try
        {
            if (harness.Format == "json_pi_models")
            {
                var root = ReadOrCreateJsonObject(configPath);
                if (root["providers"] is JsonObject providers)
                    providers.Remove(ServerKeyJson);
                WriteJsonAtomic(configPath, root);
            }
            else if (harness.Format == "json_opencode")
            {
                var root = ReadOrCreateJsonObject(configPath);
                if (root["provider"] is JsonObject providers)
                    providers.Remove(ServerKeyJson);
                if (root["model"]?.GetValue<string>() is string currentModel
                    && currentModel.StartsWith(ServerKeyJson + "/", StringComparison.OrdinalIgnoreCase))
                {
                    root.Remove("model");
                }
                WriteJsonAtomic(configPath, root);
            }
            else if (harness.Format == "json_freehand")
            {
                DisconnectFreeHandModelConfig(configPath);
                if (string.IsNullOrWhiteSpace(overrideConfigPath))
                {
                    string? wslCfg = TryFindWslFreeHandConfigPath();
                    if (!string.IsNullOrWhiteSpace(wslCfg) && File.Exists(wslCfg))
                    {
                        try { DisconnectFreeHandModelConfig(wslCfg); } catch { }
                    }
                }
            }
            else
            {
                string existing = File.ReadAllText(configPath, Encoding.UTF8);
                string cleaned = RemoveMarkedBlock(existing, ModelBlockStart, ModelBlockEnd);
                WriteTextAtomic(configPath, string.IsNullOrWhiteSpace(cleaned) ? "" : cleaned.TrimEnd() + Environment.NewLine);
            }

            return (true, $"Провайдер Brazhnichenko Hub отключён из {harness.Name}");
        }
        catch (Exception ex)
        {
            return (false, $"Ошибка отключения {harness.Name}: {ex.Message}");
        }
    }

    public static ModelHarnessGuide BuildModelHarnessGuide(
        string harnessId,
        int port,
        string activeModelFile,
        HardwareProfile? hw,
        bool engineRunning,
        int? liveEngineMaxContext = null)
    {
        var harness = GetSupportedModelHarnesses().FirstOrDefault(h => h.Id.Equals(harnessId, StringComparison.OrdinalIgnoreCase))
            ?? GetSupportedModelHarnesses()[0];
        string modelId = string.IsNullOrWhiteSpace(activeModelFile)
            ? "local-model"
            : Path.GetFileNameWithoutExtension(activeModelFile);
        int recCtx = ComputeRecommendedHarnessContext(hw, activeModelFile, liveEngineMaxContext);
        string recCtxK = recCtx >= 1_048_576 ? "1M" : $"{recCtx / 1024}K";

        string launchCmd = harness.Id switch
        {
            "pi" => $"pi --model {ServerKeyJson}/{modelId}",
            "opencode" => "opencode",
            "aider" => "aider",
            "continue" => "Открой Continue в VS Code / JetBrains → выбери Brazhnichenko Hub",
            "goose" => "goose session",
            "freehand" => "freehand",
            _ => $"curl http://127.0.0.1:{port}/v1/models"
        };

        string engineStep = engineRunning
            ? $"1. Движок уже запущен на http://127.0.0.1:{port}/v1 — можно сразу работать."
            : "1. Нажми «▶ Запустить движок» выше (или запускай Хаб флагом --engine-only).";

        string nextSteps = harness.Id switch
        {
            "pi" => $"""
                {engineStep}
                2. Открой терминал в папке проекта и запусти: {launchCmd}
                3. Внутри уже открытой сессии pi достаточно ввести /model — конфиг models.json подхватится без перезапуска.
                   Если pi ещё не установлен: {harness.InstallHint}
                """,
            "opencode" => $"""
                {engineStep}
                2. Открой терминал в папке проекта и запусти: opencode
                3. Модель {ServerKeyJson}/{modelId} уже прописана по умолчанию (переключить модель можно командой /models).
                   Если OpenCode ещё не установлен: {harness.InstallHint}
                """,
            "aider" => $"""
                {engineStep}
                2. Открой терминал в git-репозитории и запусти: aider
                3. Aider автоматически прочитает ~/.aider.conf.yml с твоей локальной моделью и API-адресом.
                   Если Aider ещё не установлен: {harness.InstallHint}
                """,
            "continue" => $"""
                {engineStep}
                2. Открой VS Code или JetBrains → панель Continue (при необходимости нажми Reload config).
                3. Выбери модель «Brazhnichenko Hub» в выпадающем списке для Chat / Edit / Apply.
                """,
            "goose" => $"""
                {engineStep}
                2. Открой терминал в папке проекта и запусти: goose session
                3. Goose использует ~/.config/goose/config.yaml с твоим локальным сервером и лимитом контекста {recCtxK}.
                """,
            "freehand" => $"""
                {engineStep}
                2. Открой терминал в папке проекта (на macOS/Linux напрямую, на Windows — в WSL2 Ubuntu) и запусти: freehand
                3. В ~/.freehand/config.json прописано подключение «Brazhnichenko Hub (Local)» (provider=openai-chat, auth=none, effort=low).
                   Для Windows + WSL2: чтобы http://127.0.0.1:{port} был виден из WSL2, добавь в %USERPROFILE%\.wslconfig секцию [wsl2] с networkingMode=mirrored и сделай wsl --shutdown.
                   Совет по моделям: с FreeHand лучше всего работает Qwen 4 Balanced (0 ошибок инструментов, 97.9% KV reuse), а для максимально быстрых прогонов на Compact — pi.
                   Установка FreeHand: {harness.InstallHint}
                """,
            _ => engineStep
        };

        double vram = hw?.DetectedVramGB ?? 12;
        double ram = hw?.DetectedRamGB ?? 16;
        string gpuName = string.IsNullOrWhiteSpace(hw?.DetectedGpuName) ? "GPU" : hw.DetectedGpuName;
        bool isQwen4 = modelId.Contains("qwen4", StringComparison.OrdinalIgnoreCase);

        var advice = new StringBuilder();
        advice.AppendLine($"• Конфигурация ПК: {gpuName} ({vram:F0} ГБ VRAM / {ram:F0} ГБ RAM)");
        advice.AppendLine($"• Рекомендуемый контекст для кодового харнесса: {recCtxK} токенов (агенты тратят ~6K–12K на системный промпт и инструменты).");
        if (isQwen4)
        {
            advice.AppendLine("• KV-кэш Qwen 4: гибрид GatedDeltaNet + QSA занимает всего ~10.5 МБ/1K в int8 (128K ≈ 1.35 ГБ, 256K ≈ 2.7 ГБ, 512K ≈ 5.4 ГБ, 1M ≈ 10.7 ГБ). В Strata KV-кэш растёт эластично (kvgrow), а при нехватке VRAM эксперты уходят в ОЗУ/SSD; таблица PLE (~10.7 ГБ) читается с SSD.");
        }
        else
        {
            advice.AppendLine("• KV-кэш: в Хабе уже включено квантование --cache-type-k q8_0 --cache-type-v q8_0 (экономит ~50% VRAM на длинном контексте почти без потерь качества).");
        }

        if (hw?.IsVulkanGpu == true)
        {
            advice.AppendLine("• Совет для Intel Arc / AMD Vulkan: держи контекст 16K–32K и параллельность 1 (--parallel 1), чтобы не выходить за пределы выделяемой GPU-памяти.");
        }
        else if (vram <= 12)
        {
            advice.AppendLine("• Совет для 8–12 ГБ VRAM: ставь контекст 16K–24K и используй MoE-модели (Qwen 4 Compact / Inkling 2 Mini Strata / Qwen 3 8B) для быстрого отклика агента.");
        }
        else if (vram >= 24 || (hw?.IsAppleSilicon == true && ram >= 32))
        {
            advice.AppendLine("• Совет для 24+ ГБ памяти: можно смело ставить 64K контекст — агент сможет держать в памяти сразу несколько крупных файлов и диффов.");
        }
        else
        {
            advice.AppendLine("• Совет для 16 ГБ VRAM: оптимально 32K контекст + 1 слот (--parallel 1) — хватает для большинства задач в pi / OpenCode без свопа.");
        }

        return new ModelHarnessGuide(
            HarnessId: harness.Id,
            HarnessName: harness.Name,
            ConfigPath: harness.ConfigPath,
            LaunchCommand: launchCmd,
            RecommendedContextTokens: recCtx,
            NextStepsRu: nextSteps.Trim(),
            HardwareAdviceRu: advice.ToString().Trim()
        );
    }

    private static void WriteFreeHandModelConfig(string configPath, string baseUrl, string modelId, bool isReasoning)
    {
        var root = ReadOrCreateJsonObject(configPath);
        string effort = isReasoning ? "low" : "none";
        var connConfig = new JsonObject
        {
            ["provider"] = "openai-chat",
            ["api_base"] = baseUrl,
            ["auth"] = "none",
            ["model"] = modelId,
            ["reasoning_effort"] = effort
        };

        if (root["connections"] is not JsonObject conns)
        {
            conns = new JsonObject();
            root["connections"] = conns;
        }
        conns[ServerKeyJson] = new JsonObject
        {
            ["name"] = "Brazhnichenko Hub (Local)",
            ["config"] = connConfig.DeepClone()
        };

        root["active_connection"] = ServerKeyJson;
        root["provider"] = "openai-chat";
        root["api_base"] = baseUrl;
        root["auth"] = "none";
        root["model"] = modelId;
        root["reasoning_effort"] = effort;

        WriteJsonAtomic(configPath, root);
    }

    private static void DisconnectFreeHandModelConfig(string configPath)
    {
        var root = ReadOrCreateJsonObject(configPath);
        if (root["connections"] is JsonObject conns)
            conns.Remove(ServerKeyJson);

        if (string.Equals(root["active_connection"]?.GetValue<string>(), ServerKeyJson, StringComparison.OrdinalIgnoreCase))
        {
            root.Remove("active_connection");
            root.Remove("api_base");
            root.Remove("auth");
            root.Remove("model");
            if (string.Equals(root["provider"]?.GetValue<string>(), "openai-chat", StringComparison.OrdinalIgnoreCase))
                root.Remove("provider");
        }
        WriteJsonAtomic(configPath, root);
    }

    private static string RemoveMarkedBlock(string text, string startMarker, string endMarker)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string pattern = Regex.Escape(startMarker) + @"[\s\S]*?" + Regex.Escape(endMarker) + @"\r?\n?";
        return Regex.Replace(text, pattern, "").Trim();
    }

    private static JsonObject ReadOrCreateJsonObject(string path)
    {
        if (!File.Exists(path)) return new JsonObject();
        string raw = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw)) return new JsonObject();
        return JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
    }

    private static void WriteJsonAtomic(string path, JsonObject root)
    {
        string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
        WriteTextAtomic(path, json);
    }

    private static void WriteTextAtomic(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
