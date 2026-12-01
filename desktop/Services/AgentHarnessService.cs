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
                ConfigPath: Path.Combine(home, ".gemini", "antigravity", "mcp_config.json"),
                DetectHintDir: Path.Combine(home, ".gemini", "antigravity"),
                DescriptionRu: "Google Antigravity IDE — ~/.gemini/antigravity/mcp_config.json",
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
            )
        ];
    }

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
            string rootKey = h.Format == "json_vscode_servers" ? "servers" : "mcpServers";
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
                string rootKey = h.Format == "json_vscode_servers" ? "servers" : "mcpServers";
                bool includeType = h.Format == "json_vscode_servers";
                ConnectJsonMcp(configPath, rootKey, mcpExe, includeType);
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
                string rootKey = h.Format == "json_vscode_servers" ? "servers" : "mcpServers";
                if (root[rootKey] is JsonObject servers)
                {
                    servers.Remove(ServerKeyJson);
                    servers.Remove("local-ai-hub");
                }
                HubConfig.AtomicWriteText(configPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            return (true, $"{h.Name}: MCP отключён.");
        }
        catch (Exception ex)
        {
            return (false, $"{h.Name}: ошибка отключения — {ex.Message}");
        }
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
}
