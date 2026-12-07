using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalAIHub.Services;

namespace LocalAIHub.Mcp;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = false };
    private static readonly JsonSerializerOptions JsonPretty = new() { WriteIndented = true };
    private static readonly AiServiceManager ServiceManager = new();
    private static readonly HuggingFaceClient HfClient = new();
    private static readonly ComfyStoryClient StoryClient = new();
    private static readonly HttpClient DelegateHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static async Task Main()
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        await using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        while (true)
        {
            string? line = await reader.ReadLineAsync();
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonNode? response = null;
            try
            {
                using var doc = JsonDocument.Parse(line);
                response = await HandleRequestAsync(doc.RootElement);
            }
            catch (Exception ex)
            {
                response = MakeError(null, -32700, $"Parse/internal error: {ex.Message}");
            }

            if (response is not null)
            {
                await writer.WriteLineAsync(response.ToJsonString(JsonOut));
            }
        }
    }

    private static async Task<JsonNode?> HandleRequestAsync(JsonElement req)
    {
        string method = req.TryGetProperty("method", out var mEl) ? mEl.GetString() ?? "" : "";
        bool hasId = req.TryGetProperty("id", out var idEl);
        JsonNode? idNode = hasId ? JsonNode.Parse(idEl.GetRawText()) : null;

        // Notifications (no id) require no response
        if (!hasId) return null;

        try
        {
            return method switch
            {
                "initialize" => MakeResult(idNode, new JsonObject
                {
                    ["protocolVersion"] = "2024-11-05",
                    ["capabilities"] = new JsonObject
                    {
                        ["tools"] = new JsonObject { ["listChanged"] = false }
                    },
                    ["serverInfo"] = new JsonObject
                    {
                        ["name"] = "local-ai-hub",
                        ["version"] = AppUpdateService.CurrentVersion
                    }
                }),
                "ping" => MakeResult(idNode, new JsonObject()),
                "tools/list" => MakeResult(idNode, new JsonObject { ["tools"] = BuildToolsList() }),
                "tools/call" => await HandleToolCallAsync(idNode, req.GetProperty("params")),
                _ => MakeError(idNode, -32601, $"Method not found: {method}")
            };
        }
        catch (Exception ex)
        {
            return MakeError(idNode, -32603, ex.Message);
        }
    }

    private static JsonArray BuildToolsList()
    {
        JsonObject Tool(string name, string desc, JsonObject props, string[]? required = null)
        {
            var reqArr = new JsonArray();
            if (required is not null) foreach (var r in required) reqArr.Add(r);
            return new JsonObject
            {
                ["name"] = name,
                ["description"] = desc,
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props,
                    ["required"] = reqArr
                }
            };
        }

        JsonObject Str(string desc) => new() { ["type"] = "string", ["description"] = desc };
        JsonObject Num(string desc) => new() { ["type"] = "number", ["description"] = desc };
        JsonObject Int(string desc) => new() { ["type"] = "integer", ["description"] = desc };
        JsonObject Bool(string desc) => new() { ["type"] = "boolean", ["description"] = desc };

        return
        [
            Tool("get_hardware_profile",
                "Detect this PC's GPU (NVIDIA CUDA, Intel Arc / AMD Vulkan, Apple Silicon Metal), VRAM, RAM, free disk space, Strata Engine compatibility, installed runtimes, and voice stack status.",
                new JsonObject()),

            Tool("lookup_gpu_wiki",
                "Query the built-in NVIDIA GPU Wiki (GTX 10-series through RTX 50-series) and RAM compatibility matrix.",
                new JsonObject
                {
                    ["series"] = Str("Optional series filter: '10', '16/20', '30', '40', '50'"),
                    ["query"] = Str("Optional model search text, e.g. '4080', '3060', '5090'"),
                    ["simulate_ram_gb"] = Num("Optional RAM in GB (e.g. 16, 32, 64) to get RAM-combination advice")
                }),

            Tool("list_recommended_models",
                "List curated AI models across text (LLM, Vision, Strata MoE), photo, and video evaluated against this PC's exact GPU+RAM (or simulated specs), with recommended context size and install status.",
                new JsonObject
                {
                    ["category"] = Str("Filter: 'all', 'text', 'photo', or 'video' (default 'all')"),
                    ["filter"] = Str("Optional text sub-filter: 'all', 'assistant', 'vision', or 'strata'"),
                    ["simulate_gpu"] = Str("Optional GPU name from wiki to simulate another PC, e.g. 'RTX 3060 12GB'"),
                    ["simulate_ram_gb"] = Num("Optional RAM in GB for simulation")
                }),

            Tool("list_installed_models",
                "List all AI model files currently installed on disk (LLM, diffusion/video, LoRAs, text encoders, VAEs, upscalers).",
                new JsonObject()),

            Tool("search_huggingface",
                "Search Hugging Face Hub for GGUF/safetensors models or list files inside a specific Hugging Face repo.",
                new JsonObject
                {
                    ["query"] = Str("Search keyword on Hugging Face Hub (e.g. 'Qwen3.8-27B GGUF')"),
                    ["repo_id"] = Str("Optional exact repo ID (e.g. 'unsloth/Qwen3.8-27B-GGUF') to list its downloadable files"),
                    ["limit"] = Int("Max search results (default 10)")
                }),

            Tool("install_model",
                "Download and SHA-256 verify either a curated Local AI Hub catalog bundle (by catalog_id) OR a custom file from Hugging Face (repo_id + remote_path). Requires an active Hugging Face login (hf_... token configured in Brazhnichenko Hub) to avoid severe anonymous rate-limiting.",
                new JsonObject
                {
                    ["catalog_id"] = Str("Curated catalog model ID from list_recommended_models (e.g. 'llm-qwen38-27b-hauhau-q3kp', 'photo-flux3-klein', 'video-wan22-fp8-svi')"),
                    ["repo_id"] = Str("Custom Hugging Face repo ID (when catalog_id is omitted)"),
                    ["remote_path"] = Str("File path inside the Hugging Face repo (when catalog_id is omitted)"),
                    ["target_folder"] = Str("Destination category for custom file: 'llm_models', 'diffusion_models', 'loras', 'text_encoders', 'vae', 'upscale_models'")
                }),

            Tool("install_runtime",
                "Install or check execution engine runtimes needed to run models: 'llama' (llama.cpp CUDA/Vulkan/Metal), 'strata' (Strata MoE Engine for Inkling 2 Mini / Qwen 3.8 Flash Next / Qwen 3.6 with SHA-256 verification), or 'comfyui' (ComfyUI Portable NVIDIA + SVI node).",
                new JsonObject
                {
                    ["runtime"] = Str("'llama', 'strata', or 'comfyui'"),
                    ["dry_run"] = Bool("If true, only resolve and return the GitHub release plan, hardware support & download size without downloading")
                },
                ["runtime"]),

            Tool("get_hub_settings",
                "Inspect Local AI Hub paths, ports, LLM backend priority (auto/strata/llama), Hugging Face auth status, active LLM model, installed runtimes, voice modules, and tuning parameters.",
                new JsonObject()),

            Tool("update_hub_settings",
                "Tune Local AI Hub internal settings (LLM backend priority auto/strata/llama, context size, fit target, temperature, idle unload; desktop STT; Wan 2.2 shift, SVI strength; active LLM model; default engines). Root data paths (llm_root, media_root, assistant_notes_dir) are locked to the desktop UI for sandbox security.",
                new JsonObject
                {
                    ["llm_backend_mode"] = Str("LLM engine priority: 'auto' (default), 'strata' (prefer Strata for compatible MoE), or 'llama'"),
                    ["llm_ctx_size"] = Int("LLM context size override (0 = auto per model, or e.g. 16384, 32768, 65536, 131072)"),
                    ["llm_fit_target_mib"] = Int("LLM VRAM headroom in MiB (0 = auto, or e.g. 512, 1024, 2048)"),
                    ["llm_temperature"] = Num("LLM sampling temperature (e.g. 0.6 - 1.0, recommended 1.0 for Qwen3/3.6/3.8)"),
                    ["llm_presence_penalty"] = Num("LLM presence penalty anti-loop (0.0 - 2.0, recommended 1.5 for Qwen3/3.6/3.8)"),
                    ["llm_dry_multiplier"] = Num("LLM DRY anti-repetition multiplier (0.0 - 2.0, recommended 0.5)"),
                    ["llm_reasoning_budget"] = Int("Max thinking tokens per reply (-1 = unlimited, 0 = disable thinking, 4096 = recommended anti-loop cap)"),
                    ["llm_idle_unload_minutes"] = Int("Auto-unload LLM after idle minutes (0 = disabled, or e.g. 10, 15, 30, 60)"),
                    ["active_llm_file"] = Str("Filename of installed .gguf or .strata model in LLM models folder to set active"),
                    ["desktop_stt_model"] = Str("Desktop offline STT model: 'gigaam-v2-ru', 'parakeet-tdt-v3', or 'whisper'"),
                    ["desktop_assistant_auto_web_search"] = Bool("Default state of Web Search toggle in Alt+Space Personal Assistant"),
                    ["wan_shift"] = Num("Wan 2.2 ModelSamplingSD3 shift (2.0 - 10.0, default 5.0)"),
                    ["wan_svi_high_lightning_strength"] = Num("Wan 2.2 Lightning HIGH LoRA strength when stacked with SVI 2.0 Pro (0.4 - 1.2, default 0.85)"),
                    ["wan_svi_tail_frames"] = Int("Number of trailing frames for SVI 2.0 Pro motion velocity (1 or 5, default 5)"),
                    ["default_photo_engine"] = Str("'flux3', 'zimage', or 'qwen21'"),
                    ["default_video_engine"] = Str("'wan14b_fp8', 'wan14b', 'wan14b_q6', or 'ltx25'")
                }),

            Tool("manage_service",
                "Check status, start (with automatic GPU switching), or stop local AI services ('qwen', 'comfyui', or 'all').",
                new JsonObject
                {
                    ["action"] = Str("'status', 'start', 'stop', or 'stop_all'"),
                    ["service"] = Str("'qwen' or 'comfyui' (required for start/stop)")
                },
                ["action"]),

            Tool("get_director_context",
                "Read the Studio Director context markdown (installed models, prompt grammar, ref_mode rules) so you can write optimal multi-stage photo/video scripts.",
                new JsonObject()),

            Tool("create_video_story_pipeline",
                "Create and save a complete multi-stage Video Story (Step 0 starter photo + Stages 1..N with ref_mode, bridge_prompt, and negative_prompt) into Local AI Hub's video_story.json, and optionally execute the render pipeline.",
                new JsonObject
                {
                    ["starter_prompt"] = Str("English Step 0 anchor still-frame prompt (optional if use_starter_frame=false)"),
                    ["starter_engine"] = Str("'flux3' (default), 'zimage', or 'qwen21'"),
                    ["negative_prompt"] = Str("Style-specific English negative prompt"),
                    ["engine"] = Str("Video engine if run_now=true: 'wan14b_fp8' (default), 'wan14b', 'wan14b_q6', 'ltx25'"),
                    ["width"] = Int("Video width if run_now=true (default 832; use 480 for 9:16 vertical)"),
                    ["height"] = Int("Video height if run_now=true (default 480; use 832 for 9:16 vertical)"),
                    ["duration_sec"] = Int("Clip length in seconds per stage: 3, 4, or 5 (default 5)"),
                    ["run_now"] = Bool("If true, immediately starts ComfyUI, renders Step 0 + all stages, and concatenates the final MP4 (takes several minutes)"),
                    ["stages"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Ordered list of video stages [{prompt, ref_mode, bridge_prompt}]",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["prompt"] = Str("English video prompt for this stage"),
                                ["ref_mode"] = Str("'svi_pro' (default), 'flux3_bridge', 'prev_only', 'prev_to_anchor', 'anchor_only'"),
                                ["bridge_prompt"] = Str("Static English frame prompt when ref_mode='flux3_bridge'")
                            },
                            ["required"] = new JsonArray("prompt")
                        }
                    }
                },
                ["stages"]),

            Tool("create_photo_story_pipeline",
                "Create and save a multi-stage Photo Story (character anchor + sequential scenes) into Local AI Hub's photo_story.json.",
                new JsonObject
                {
                    ["stages"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Ordered list of photo stages [{prompt, use_anchor_ref, use_prev_ref}]",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["prompt"] = Str("English photo prompt"),
                                ["use_anchor_ref"] = Bool("Use Stage 1 as character anchor (default true for stage 2+)"),
                                ["use_prev_ref"] = Bool("Also use previous stage as composition reference")
                            },
                            ["required"] = new JsonArray("prompt")
                        }
                    }
                },
                ["stages"]),

            Tool("web_search",
                "Run Brazhnichenko Hub Hybrid Web Search 2.0 (Bing RSS + Hugging Face READMEs + GitHub Repos + clean page excerpts, optional Tavily/Brave keys) with context-aware query optimization.",
                new JsonObject
                {
                    ["query"] = Str("Search query (Russian or English)"),
                    ["previous_context"] = Str("Optional previous user question to resolve follow-up refinements automatically")
                },
                ["query"]),

            Tool("list_notes",
                "List or search sandboxed Obsidian-compatible Markdown (.md) notes in the Personal Assistant Notes directory.",
                new JsonObject
                {
                    ["search_query"] = Str("Optional keyword filter across title and content"),
                    ["tag_filter"] = Str("Optional #tag filter (without #)"),
                    ["include_body"] = Bool("If true, include full Markdown body for each note (default false)")
                }),

            Tool("save_note",
                "Create a new sandboxed Obsidian-compatible Markdown (.md) note with YAML frontmatter inside the configured Notes directory.",
                new JsonObject
                {
                    ["title"] = Str("Note title"),
                    ["body_markdown"] = Str("Markdown note body"),
                    ["tags"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Optional list of tag strings (e.g. ['work', 'ideas'])",
                        ["items"] = new JsonObject { ["type"] = "string" }
                    }
                },
                ["title", "body_markdown"]),

            Tool("manage_reminders",
                "List, create, or cancel local persistent reminders stored in Brazhnichenko Hub.",
                new JsonObject
                {
                    ["action"] = Str("'list', 'add', or 'cancel'"),
                    ["text"] = Str("Reminder text (required for 'add')"),
                    ["delay_minutes"] = Num("Minutes from now until reminder fires (for 'add', e.g. 15)"),
                    ["id"] = Str("Reminder ID to cancel (required for 'cancel')")
                },
                ["action"]),

            Tool("query_hub_knowledge",
                "Query Brazhnichenko Hub's live BM25 RAG knowledge base (current hardware, Strata MoE, Vision mmproj, NVIDIA/Apple GPU wiki, troubleshooting runbooks).",
                new JsonObject
                {
                    ["query"] = Str("Question or topic in Russian or English"),
                    ["top_k"] = Int("Number of top knowledge chunks to return (default 4, max 8)")
                },
                ["query"]),

            Tool("install_voice_module",
                "Check status or 1-click install local offline speech modules: Sherpa-ONNX ('gigaam' Russian / 'parakeet' RU+EN), 'whisper' STT, or 'piper' HD Russian TTS.",
                new JsonObject
                {
                    ["module"] = Str("'status', 'gigaam', 'parakeet', 'whisper', or 'piper'")
                },
                ["module"]),

            Tool("delegate_to_local_llm",
                "Delegate a coding, unit-test, refactoring, code-review, summarization, extraction, translation, or privacy-sensitive subtask to the local LLM running in Brazhnichenko Hub ($0/token, 100% offline, llama.cpp or Strata MoE). Automatically starts the local engine when auto_start=true.",
                new JsonObject
                {
                    ["prompt"] = Str("Clear, self-contained instruction for the local subagent"),
                    ["task_type"] = Str("Preset role: 'tests', 'refactor', 'code_review', 'summarize', 'extract', 'translate', 'draft', or 'general' (default 'general')"),
                    ["context"] = Str("Optional source code, diff, log excerpt, or text to process"),
                    ["system_prompt"] = Str("Optional custom system prompt overriding the task_type preset"),
                    ["model_file"] = Str("Optional installed .gguf or .strata filename override (defaults to active Hub LLM)"),
                    ["temperature"] = Num("Sampling temperature (default 0.2 for deterministic coding)"),
                    ["max_tokens"] = Int("Max completion tokens (default 2048, max 16384)"),
                    ["auto_start"] = Bool("If true (default), automatically starts or switches the local LLM engine before inference")
                },
                ["prompt"]),

            Tool("get_engine_connection_info",
                "Get live connection details for Brazhnichenko Hub's pure local LLM engine: OpenAI Base URL (/v1), Anthropic Messages Base URL, running status, active model ID, planned/active backend (llama/strata), and list of installed .gguf/.strata models.",
                new JsonObject()),

            Tool("enqueue_pipeline_task",
                "Enqueue a feature into Brazhnichenko Hub's single-GPU 4-stage Ralph Pipeline FIFO queue (1. SPEC/TASKS -> 2. TDD Dev -> 3. QA -> 4. Read-Only Review over pi -p + local Strata). Supports both Full mode (pass goal) and Hybrid mode (pass inline spec_markdown + tasks_markdown or spec_dir to skip Stage 1 and execute Stages 2-4 locally at $0/token).",
                new JsonObject
                {
                    ["repo_path"] = Str("Absolute path to the target local folder/git repository (auto-created and git-initialized if new/empty)"),
                    ["init_template"] = Str("Starter scaffold when repo_path is a brand-new/empty folder: 'auto' (default), 'js', 'dotnet', 'python', or 'blank'"),
                    ["feature_slug"] = Str("Short feature slug (creates isolated git worktree + branch feat/<slug>)"),
                    ["goal"] = Str("High-level feature goal for Stage 1 PM decomposition (required when not using hybrid spec_markdown/spec_dir)"),
                    ["spec_markdown"] = Str("Optional inline SPEC.md authored by the caller (activates Hybrid mode: skips Stage 1, runs Stages 2-4 locally)"),
                    ["tasks_markdown"] = Str("Optional inline TASKS.md with `- [ ] T1: ...` checkboxes (paired with spec_markdown for Hybrid mode)"),
                    ["spec_dir"] = Str("Optional directory path containing external SPEC.md and TASKS.md (activates Hybrid mode)"),
                    ["test_command"] = Str("Optional deterministic test gate command (e.g. 'node --test', 'dotnet test', 'pytest'; auto-detected if omitted)"),
                    ["pause_after_stage1"] = Bool("Pause in WAIT_APPROVAL after Stage 1 for human spec review (default true)"),
                    ["use_worktree"] = Bool("Run inside an isolated git worktree (default true)"),
                    ["max_fix_cycles"] = Int("Max QA/Review -> Dev fix bounce-back cycles (1-5, default 2)"),
                    ["run_now"] = Bool("If false (default), adds to Brazhnichenko Hub's persistent FIFO queue (visible in the Pipeline tab). If true, starts executing the queue immediately.")
                },
                ["repo_path", "feature_slug"]),

            Tool("get_pipeline_status",
                "Inspect Brazhnichenko Hub's Ralph Pipeline FIFO queue: job statuses (QUEUED, RUNNING, WAIT_APPROVAL, NEEDS_HUMAN, DONE, FAILED), current stage, subtask progress, Strata speed/KV reuse metrics, and optional REVIEW.md content.",
                new JsonObject
                {
                    ["job_id"] = Str("Optional job ID or feature slug filter"),
                    ["include_review"] = Bool("Include REVIEW.md content for matching jobs when available (default true)")
                }),
        ];
    }

    private static async Task<JsonNode> HandleToolCallAsync(JsonNode? idNode, JsonElement callParams)
    {
        string name = callParams.GetProperty("name").GetString() ?? "";
        JsonElement args = callParams.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.Object
            ? aEl
            : default;

        try
        {
            string resultText = name switch
            {
                "get_hardware_profile" => await ToolGetHardwareProfileAsync(),
                "lookup_gpu_wiki" => ToolLookupGpuWiki(args),
                "list_recommended_models" => await ToolListRecommendedModelsAsync(args),
                "list_installed_models" => ToolListInstalledModels(),
                "search_huggingface" => await ToolSearchHuggingFaceAsync(args),
                "install_model" => await ToolInstallModelAsync(args),
                "install_runtime" => await ToolInstallRuntimeAsync(args),
                "get_hub_settings" => await ToolGetHubSettingsAsync(),
                "update_hub_settings" => ToolUpdateHubSettings(args),
                "manage_service" => await ToolManageServiceAsync(args),
                "get_director_context" => ServiceManager.LoadMediaDirectorContext(),
                "create_video_story_pipeline" => await ToolCreateVideoStoryAsync(args),
                "create_photo_story_pipeline" => ToolCreatePhotoStory(args),
                "web_search" => await ToolWebSearchAsync(args),
                "list_notes" => ToolListNotes(args),
                "save_note" => ToolSaveNote(args),
                "manage_reminders" => ToolManageReminders(args),
                "query_hub_knowledge" => await ToolQueryHubKnowledgeAsync(args),
                "install_voice_module" => await ToolInstallVoiceModuleAsync(args),
                "delegate_to_local_llm" => await ToolDelegateToLocalLlmAsync(args),
                "get_engine_connection_info" => await ToolGetEngineConnectionInfoAsync(),
                "enqueue_pipeline_task" => await ToolEnqueuePipelineTaskAsync(args),
                "get_pipeline_status" => ToolGetPipelineStatus(args),
                _ => throw new ArgumentException($"Unknown tool: {name}")
            };

            return MakeResult(idNode, new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = resultText }
                },
                ["isError"] = false
            });
        }
        catch (Exception ex)
        {
            return MakeResult(idNode, new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = $"Error in {name}: {ex.Message}" }
                },
                ["isError"] = true
            });
        }
    }

    private static string? GetStr(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? GetInt(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.TryGetInt32(out int i) ? i : null;

    private static double? GetDouble(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.TryGetDouble(out double d) ? d : null;

    private static bool? GetBool(JsonElement args, string key) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : null;

    private static async Task<HardwareProfile> DetectCurrentHardwareAsync()
    {
        var m = await ServiceManager.GetSystemMetricsAsync();
        double vramGb = m.Gpu is not null ? Math.Round(m.Gpu.VramTotalMiB / 1024.0, 1) : 0;
        return HardwareAdvisor.BuildProfile(m.Gpu?.Name, vramGb, m.RamTotalGB, m.DiskFreeDGB);
    }

    private static async Task<string> ToolGetHardwareProfileAsync()
    {
        var hw = await DetectCurrentHardwareAsync();
        return JsonSerializer.Serialize(new
        {
            hub_version = AppUpdateService.CurrentVersion,
            hardware = hw,
            strata_support = RuntimeInstaller.EvaluateStrataHardwareSupport(hw),
            runtimes = RuntimeInstaller.GetStatus(),
            sherpa_stt = SherpaDesktopSttEngine.GetStatus(),
            voice = LocalVoiceService.GetStatus()
        }, JsonPretty);
    }

    private static string ToolLookupGpuWiki(JsonElement args)
    {
        string? series = GetStr(args, "series");
        string? query = GetStr(args, "query");
        double? simRam = GetDouble(args, "simulate_ram_gb");

        var list = HardwareAdvisor.GpuWiki.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(series))
            list = list.Where(g => g.Series.Equals(series.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query))
            list = list.Where(g => g.ModelName.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                   g.Architecture.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));

        var matched = list.ToList();
        object payload = simRam.HasValue && matched.Count > 0
            ? new
            {
                count = matched.Count,
                ram_combo_advice = HardwareAdvisor.DescribeRamTier(simRam.Value, matched[0].VramGB),
                gpus = matched
            }
            : new { count = matched.Count, gpus = matched };

        return JsonSerializer.Serialize(payload, JsonPretty);
    }

    private static async Task<string> ToolListRecommendedModelsAsync(JsonElement args)
    {
        string category = (GetStr(args, "category") ?? "all").ToLowerInvariant();
        string filter = (GetStr(args, "filter") ?? "all").ToLowerInvariant();
        string? simGpu = GetStr(args, "simulate_gpu");
        double? simRam = GetDouble(args, "simulate_ram_gb");

        HardwareProfile hw;
        if (!string.IsNullOrWhiteSpace(simGpu))
        {
            var g = HardwareAdvisor.MatchGpu(simGpu, 0)
                ?? HardwareAdvisor.GpuWiki.FirstOrDefault(x => x.ModelName.Contains(simGpu, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"GPU '{simGpu}' not found in NVIDIA 10-50 series wiki.");
            hw = HardwareAdvisor.BuildSimulatedProfile(g, simRam ?? 32);
        }
        else
        {
            hw = await DetectCurrentHardwareAsync();
            if (simRam.HasValue)
                hw = HardwareAdvisor.BuildProfile(hw.DetectedGpuName, hw.DetectedVramGB, simRam.Value, hw.FreeDiskGB);
        }

        var items = ModelCatalog.All
            .Where(m => category == "all" || m.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
            .Where(m => filter switch
            {
                "assistant" => m.IsAssistantRecommended,
                "vision" => m.HasVision,
                "strata" => m.PreferredEngine is "strata" or "llama_or_strata",
                _ => true
            })
            .Select(m =>
            {
                var fit = HardwareAdvisor.EvaluateModel(m, hw);
                var (allInstalled, present, total, missingGB) = ModelCatalog.CheckInstallState(m);
                return new
                {
                    id = m.Id,
                    category = m.Category,
                    name = m.Name,
                    short_tag = m.ShortTag,
                    preferred_engine = m.PreferredEngine,
                    is_moe = m.IsMoe,
                    has_vision = m.HasVision,
                    is_assistant_recommended = m.IsAssistantRecommended,
                    total_size_gb = m.TotalSizeGB,
                    gated = m.IsGated,
                    placement = fit.Placement.ToString(),
                    fit_level = fit.Level.ToString(),
                    badge = fit.BadgeText,
                    reason = fit.ReasonRu,
                    estimated_speed = fit.EstimatedSpeedHint,
                    recommended_ctx_tokens = fit.RecommendedCtxTokens,
                    recommended_ctx_hint = fit.RecommendedCtxHint,
                    installed = allInstalled,
                    files_present = $"{present}/{total}",
                    missing_gb = missingGB,
                    summary = m.SummaryRu
                };
            })
            .OrderBy(x => x.category)
            .ThenBy(x => x.fit_level)
            .ToList();

        return JsonSerializer.Serialize(new
        {
            hardware = hw.OverallTierSummaryRu,
            strata_support = RuntimeInstaller.EvaluateStrataHardwareSupport(hw),
            ram_advice = hw.RamAdviceRu,
            models = items
        }, JsonPretty);
    }

    private static string ToolListInstalledModels()
    {
        var list = ServiceManager.ScanInstalledModels();
        return JsonSerializer.Serialize(new
        {
            count = list.Count,
            total_gb = Math.Round(list.Sum(m => m.SizeGB), 2),
            models = list
        }, JsonPretty);
    }

    private static async Task<string> ToolSearchHuggingFaceAsync(JsonElement args)
    {
        string? repoId = GetStr(args, "repo_id");
        if (!string.IsNullOrWhiteSpace(repoId))
        {
            var files = await HfClient.ListModelFilesAsync(repoId.Trim());
            return JsonSerializer.Serialize(new
            {
                repo_id = repoId.Trim(),
                file_count = files.Count,
                files = files.Select(f => new { f.Path, size_gb = Math.Round(f.SizeBytes / (1024.0 * 1024 * 1024), 2), f.Sha256 })
            }, JsonPretty);
        }

        string query = GetStr(args, "query") ?? throw new ArgumentException("Provide either 'query' or 'repo_id'.");
        int limit = GetInt(args, "limit") ?? 10;
        var repos = await HfClient.SearchModelsAsync(query, limit);
        return JsonSerializer.Serialize(new { query, results = repos }, JsonPretty);
    }

    private static async Task<string> ToolInstallModelAsync(JsonElement args)
    {
        // Require a valid Hugging Face login before downloading multi-GB models via MCP
        // (anonymous downloads are heavily throttled and gated models fail).
        string? hfToken = HubConfig.GetHuggingFaceToken();
        if (string.IsNullOrWhiteSpace(hfToken))
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                auth_required = true,
                error = "Требуется вход в Hugging Face (токен hf_...) перед скачиванием моделей через MCP: без авторизации скорость сильно ограничена. Подключите токен в Brazhnichenko Hub (Система → Токен Hugging Face) и повторите вызов.",
                tokens_url = "https://huggingface.co/settings/tokens"
            }, JsonPretty);
        }

        var hfStatus = await HfClient.VerifyTokenAsync(hfToken);
        if (!hfStatus.Connected)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                auth_required = true,
                error = $"Токен Hugging Face недействителен или не удалось проверить вход ({hfStatus.Error ?? "ошибка авторизации"}). Обновите токен в Brazhnichenko Hub (Система → Токен Hugging Face) и повторите вызов.",
                tokens_url = "https://huggingface.co/settings/tokens"
            }, JsonPretty);
        }

        var lastProgressLog = DateTime.MinValue;
        void LogProgress(string prefix, HfDownloadProgress p)
        {
            var now = DateTime.UtcNow;
            if (p.Percent < 100 && (now - lastProgressLog).TotalSeconds < 2.0) return;
            lastProgressLog = now;
            Console.Error.WriteLine($"{prefix} {p.CurrentFile}: {p.Percent:F1}% ({p.SpeedMBs:F1} MB/s) - {p.StatusText}");
        }

        string? catalogId = GetStr(args, "catalog_id");
        if (!string.IsNullOrWhiteSpace(catalogId))
        {
            var spec = ModelCatalog.FindById(catalogId.Trim())
                ?? throw new ArgumentException($"Catalog ID '{catalogId}' not found. Call list_recommended_models first.");
            await HfClient.InstallCatalogBundleAsync(spec, p => LogProgress($"[install {p.FileIndex}/{p.TotalFiles}]", p));
            return JsonSerializer.Serialize(new
            {
                success = true,
                catalog_id = spec.Id,
                name = spec.Name,
                hf_user = hfStatus.Username,
                files_installed = spec.Files.Length
            }, JsonPretty);
        }

        string repoId = GetStr(args, "repo_id") ?? throw new ArgumentException("Provide 'catalog_id' or ('repo_id' + 'remote_path').");
        string remotePath = GetStr(args, "remote_path") ?? throw new ArgumentException("Provide 'remote_path'.");
        string targetFolder = (GetStr(args, "target_folder") ?? "llm_models").ToLowerInvariant();
        string fileName = Path.GetFileName(remotePath);
        string destPath = targetFolder switch
        {
            "llm_models" => Path.Combine(HubConfig.LlmModelsDir, fileName),
            "diffusion_models" => Path.Combine(HubConfig.ComfyModelsDir, "diffusion_models", fileName),
            "loras" => Path.Combine(HubConfig.ComfyModelsDir, "loras", fileName),
            "text_encoders" => Path.Combine(HubConfig.ComfyModelsDir, "text_encoders", fileName),
            "vae" => Path.Combine(HubConfig.ComfyModelsDir, "vae", fileName),
            "upscale_models" => Path.Combine(HubConfig.ComfyModelsDir, "upscale_models", fileName),
            _ => throw new ArgumentException($"Unknown target_folder: {targetFolder}")
        };

        await HfClient.DownloadSingleFileAsync(fileName, repoId.Trim(), remotePath.Trim(), destPath, 1, 1, p => LogProgress("[install]", p));
        return JsonSerializer.Serialize(new { success = true, repo_id = repoId, hf_user = hfStatus.Username, saved_to = destPath }, JsonPretty);
    }

    private static async Task<string> ToolInstallRuntimeAsync(JsonElement args)
    {
        string runtime = (GetStr(args, "runtime") ?? "").Trim().ToLowerInvariant();
        bool dryRun = GetBool(args, "dry_run") ?? false;
        var hw = await DetectCurrentHardwareAsync();
        var installer = new RuntimeInstaller();

        if (runtime is "llama" or "llama.cpp")
        {
            if (dryRun)
            {
                var plan = await installer.ResolveLatestLlamaPlanAsync(hw);
                return JsonSerializer.Serialize(new
                {
                    runtime = "llama",
                    dry_run = true,
                    already_installed = RuntimeInstaller.IsLlamaInstalled(),
                    tag = plan.TagName,
                    backend = plan.BackendLabel,
                    total_mb = Math.Round(plan.TotalBytes / 1048576.0, 1),
                    assets = plan.Assets.Select(a => new { a.Name, size_mb = Math.Round(a.SizeBytes / 1048576.0, 1) })
                }, JsonPretty);
            }
            var prog = new Progress<RuntimeInstallProgress>(p =>
                Console.Error.WriteLine($"[runtime llama] {p.Stage} ({p.Percent:F1}%, {p.SpeedMBs:F1} MB/s)"));
            string msg = await installer.InstallLlamaCppAsync(hw, prog);
            return JsonSerializer.Serialize(new { success = true, runtime = "llama", message = msg, status = RuntimeInstaller.GetStatus() }, JsonPretty);
        }

        if (runtime is "strata" or "strata-engine")
        {
            var support = RuntimeInstaller.EvaluateStrataHardwareSupport(hw);
            if (dryRun)
            {
                if (!support.Supported)
                {
                    return JsonSerializer.Serialize(new
                    {
                        runtime = "strata",
                        dry_run = true,
                        supported = false,
                        backend = support.BackendLabel,
                        reason = support.ReasonRu
                    }, JsonPretty);
                }
                var plan = await installer.ResolveLatestStrataPlanAsync();
                return JsonSerializer.Serialize(new
                {
                    runtime = "strata",
                    dry_run = true,
                    supported = true,
                    already_installed = RuntimeInstaller.IsStrataInstalled(),
                    version = plan.Version,
                    platform = plan.PlatformKey,
                    backend = support.BackendLabel,
                    file_name = plan.FileName,
                    total_mb = Math.Round(plan.SizeBytes / 1048576.0, 1),
                    sha256 = plan.ExpectedSha256
                }, JsonPretty);
            }
            var prog = new Progress<RuntimeInstallProgress>(p =>
                Console.Error.WriteLine($"[runtime strata] {p.Stage} ({p.Percent:F1}%, {p.SpeedMBs:F1} MB/s)"));
            string msg = await installer.InstallStrataAsync(hw, prog);
            return JsonSerializer.Serialize(new { success = true, runtime = "strata", message = msg, status = RuntimeInstaller.GetStatus() }, JsonPretty);
        }

        if (runtime is "comfyui" or "comfy")
        {
            if (dryRun)
            {
                var plan = await installer.ResolveLatestComfyPlanAsync(hw);
                return JsonSerializer.Serialize(new
                {
                    runtime = "comfyui",
                    dry_run = true,
                    already_installed = RuntimeInstaller.IsComfyInstalled(),
                    tag = plan.TagName,
                    variant = plan.VariantLabel,
                    total_mb = Math.Round(plan.Asset.SizeBytes / 1048576.0, 1),
                    asset = plan.Asset.Name
                }, JsonPretty);
            }
            var prog = new Progress<RuntimeInstallProgress>(p =>
                Console.Error.WriteLine($"[runtime comfyui] {p.Stage} ({p.Percent:F1}%, {p.SpeedMBs:F1} MB/s)"));
            string msg = await installer.InstallComfyUiAsync(hw, prog);
            return JsonSerializer.Serialize(new { success = true, runtime = "comfyui", message = msg, status = RuntimeInstaller.GetStatus() }, JsonPretty);
        }

        throw new ArgumentException("Provide runtime: 'llama', 'strata', or 'comfyui'.");
    }

    private static async Task<string> ToolGetHubSettingsAsync()
    {
        HubConfig.Reload();
        var hw = await DetectCurrentHardwareAsync();
        var hf = await HfClient.VerifyTokenAsync();
        string activeLlm = ServiceManager.GetActiveLlmFileName();
        var strataSupport = RuntimeInstaller.EvaluateStrataHardwareSupport(hw);
        string plannedEngine = AiServiceManager.ResolveLlmEngineForModel(
            activeLlm,
            HubConfig.Current.LlmBackendMode,
            RuntimeInstaller.IsLlamaInstalled(),
            RuntimeInstaller.IsStrataInstalled(),
            strataSupport.Supported);

        return JsonSerializer.Serialize(new
        {
            hub_version = AppUpdateService.CurrentVersion,
            config_file = HubConfig.ConfigFilePath,
            config = HubConfig.SanitizeForExternalOutput(HubConfig.Current),
            runtimes = RuntimeInstaller.GetStatus(),
            strata_support = strataSupport,
            sherpa_stt = SherpaDesktopSttEngine.GetStatus(),
            voice = LocalVoiceService.GetStatus(),
            notes_dir = HubConfig.AssistantNotesDir,
            active_llm = activeLlm,
            planned_llm_engine = plannedEngine,
            available_llms = ServiceManager.GetAvailableLlmModels().Select(m => m.FileName),
            huggingface = hf
        }, JsonPretty);
    }

    private static string ToolUpdateHubSettings(JsonElement args)
    {
        // Security sandbox guard: MCP clients must never redirect executable roots or escape Notes sandbox
        foreach (string forbidden in new[] { "llm_root", "media_root", "assistant_notes_dir" })
        {
            if (GetStr(args, forbidden) is string val && !string.IsNullOrWhiteSpace(val))
                throw new UnauthorizedAccessException($"Изменение '{forbidden}' запрещено через MCP по соображениям безопасности (песочница). Измените путь вручную в Brazhnichenko Hub → Система.");
        }

        HubConfig.Reload();
        var cfg = HubConfig.Current;

        if (GetStr(args, "llm_backend_mode") is string bm && bm.Trim().ToLowerInvariant() is "auto" or "strata" or "llama")
            cfg.LlmBackendMode = bm.Trim().ToLowerInvariant();
        if (GetInt(args, "llm_ctx_size") is int ctx) cfg.LlmCtxSize = Math.Max(0, ctx);
        if (GetInt(args, "llm_fit_target_mib") is int fit) cfg.LlmFitTargetMiB = Math.Max(0, fit);
        if (GetDouble(args, "llm_temperature") is double temp) cfg.LlmTemperature = Math.Clamp(temp, 0.0, 2.0);
        if (GetDouble(args, "llm_presence_penalty") is double pres) cfg.LlmPresencePenalty = Math.Clamp(pres, 0.0, 2.0);
        if (GetDouble(args, "llm_dry_multiplier") is double dry) cfg.LlmDryMultiplier = Math.Clamp(dry, 0.0, 2.0);
        if (GetInt(args, "llm_reasoning_budget") is int tb) cfg.LlmReasoningBudget = Math.Max(-1, tb);
        if (GetInt(args, "llm_idle_unload_minutes") is int idle) cfg.LlmIdleUnloadMinutes = Math.Max(0, idle);
        if (GetStr(args, "desktop_stt_model") is string stt && stt.Trim().ToLowerInvariant() is "gigaam-v2-ru" or "parakeet-tdt-v3" or "whisper")
            cfg.DesktopSttModel = stt.Trim().ToLowerInvariant();
        if (GetBool(args, "desktop_assistant_auto_web_search") is bool autoWeb)
            cfg.DesktopAssistantAutoWebSearch = autoWeb;
        if (GetDouble(args, "wan_shift") is double shift) cfg.WanShift = Math.Clamp(shift, 2.0, 10.0);
        if (GetDouble(args, "wan_svi_high_lightning_strength") is double lstr) cfg.WanSviHighLightningStrength = Math.Clamp(lstr, 0.4, 1.2);
        if (GetInt(args, "wan_svi_tail_frames") is int tail) cfg.WanSviTailFrames = Math.Clamp(tail, 1, 9);
        if (GetStr(args, "default_photo_engine") is string pe && pe is "flux3" or "zimage" or "qwen21") cfg.DefaultPhotoEngine = pe;
        if (GetStr(args, "default_video_engine") is string ve && ve is "wan14b_fp8" or "wan14b" or "wan14b_q6" or "ltx25") cfg.DefaultVideoEngine = ve;
        HubConfig.Save();

        if (GetStr(args, "active_llm_file") is string activeLlm && !string.IsNullOrWhiteSpace(activeLlm))
            ServiceManager.SetActiveLlmFileName(Path.GetFileName(activeLlm.Trim()));

        return JsonSerializer.Serialize(new
        {
            success = true,
            updated = HubConfig.SanitizeForExternalOutput(cfg),
            active_llm = ServiceManager.GetActiveLlmFileName()
        }, JsonPretty);
    }

    private static async Task<string> ToolManageServiceAsync(JsonElement args)
    {
        string action = (GetStr(args, "action") ?? "status").ToLowerInvariant();
        string? svc = GetStr(args, "service")?.ToLowerInvariant();

        if (action == "status")
        {
            var statuses = await ServiceManager.GetAllStatusesAsync();
            var metrics = await ServiceManager.GetSystemMetricsAsync();
            return JsonSerializer.Serialize(new { statuses, metrics }, JsonPretty);
        }
        if (action == "stop_all")
        {
            await ServiceManager.StopAllGpuAsync();
            return JsonSerializer.Serialize(new { success = true, message = "All GPU services stopped." });
        }
        if (svc is not ("qwen" or "comfyui"))
            throw new ArgumentException("service must be 'qwen' or 'comfyui'.");

        if (action == "start")
        {
            await ServiceManager.SwitchAndStartAsync(svc, msg => Console.Error.WriteLine($"[service] {msg}"));
            return JsonSerializer.Serialize(new { success = true, service = svc, status = "running" });
        }
        if (action == "stop")
        {
            await ServiceManager.StopServiceAsync(svc);
            return JsonSerializer.Serialize(new { success = true, service = svc, status = "stopped" });
        }
        throw new ArgumentException($"Unknown action: {action}");
    }

    private static async Task<string> ToolCreateVideoStoryAsync(JsonElement args)
    {
        if (!args.TryGetProperty("stages", out var stagesEl) || stagesEl.ValueKind != JsonValueKind.Array || stagesEl.GetArrayLength() == 0)
            throw new ArgumentException("stages array must contain at least 1 stage.");

        string starterPrompt = GetStr(args, "starter_prompt") ?? "";
        string starterEngine = GetStr(args, "starter_engine") ?? "flux3";
        string negPrompt = GetStr(args, "negative_prompt") ?? "";
        string engine = GetStr(args, "engine") ?? HubConfig.Current.DefaultVideoEngine;
        int w = GetInt(args, "width") ?? 832;
        int h = GetInt(args, "height") ?? 480;
        int dur = GetInt(args, "duration_sec") ?? 5;
        bool runNow = GetBool(args, "run_now") ?? false;

        var project = new VideoStoryProject
        {
            UseStarterFrame = !string.IsNullOrWhiteSpace(starterPrompt),
            StarterEngine = starterEngine,
            StarterPrompt = starterPrompt,
            NegativePrompt = negPrompt,
            Stages = []
        };

        int idx = 1;
        foreach (var stEl in stagesEl.EnumerateArray())
        {
            string p = stEl.TryGetProperty("prompt", out var pEl) ? pEl.GetString() ?? "" : "";
            string rm = stEl.TryGetProperty("ref_mode", out var rEl) ? rEl.GetString() ?? "svi_pro" : "svi_pro";
            string bp = stEl.TryGetProperty("bridge_prompt", out var bEl) ? bEl.GetString() ?? "" : "";
            project.Stages.Add(new VideoStoryStage
            {
                Index = idx++,
                Prompt = p.Trim(),
                RefMode = rm,
                BridgePrompt = bp.Trim()
            });
        }

        Directory.CreateDirectory(HubConfig.StoriesRoot);
        string storyFile = Path.Combine(HubConfig.StoriesRoot, "video_story.json");
        File.WriteAllText(storyFile, JsonSerializer.Serialize(project, JsonPretty), Encoding.UTF8);

        if (!runNow)
        {
            return JsonSerializer.Serialize(new
            {
                success = true,
                saved_to = storyFile,
                stages_count = project.Stages.Count,
                note = "Video Story saved! Open Local AI Hub -> 'Видео-история' and click '▶ Запустить пайплайн', or call create_video_story_pipeline with run_now=true."
            }, JsonPretty);
        }

        // Execute full pipeline via ComfyUI
        await ServiceManager.SwitchAndStartAsync("comfyui", msg => Console.Error.WriteLine($"[comfy] {msg}"));
        string framesDir = Path.Combine(HubConfig.StoriesRoot, "video_frames");
        if (project.UseStarterFrame)
        {
            var (sp, _) = await StoryClient.GeneratePhotoStageAsync(project.StarterEngine, project.StarterPrompt, w, h, null, null, "stories/mcp_starter");
            project.StarterImagePath = sp;
            File.WriteAllText(storyFile, JsonSerializer.Serialize(project, JsonPretty), Encoding.UTF8);
        }

        for (int i = 0; i < project.Stages.Count; i++)
        {
            var st = project.Stages[i];
            string? startImg = i == 0 ? project.StarterImagePath : (st.RefMode == "anchor_only" ? project.StarterImagePath : project.Stages[i - 1].LastFramePath);
            string? prevVid = i > 0 ? project.Stages[i - 1].OutputVideoPath : null;
            string? anchorImg = i > 0 && st.RefMode is "svi_pro" or "flux3_bridge" or "prev_to_anchor" ? project.StarterImagePath : null;

            var (vp, pp, lf, seed) = await StoryClient.GenerateVideoStageAsync(
                engine, st.Prompt, w, h, dur, startImg, anchorImg, st.RefMode,
                $"stories/mcp_stage_{i + 1}", framesDir, null, null, default, null, st.BridgePrompt, prevVid, project.NegativePrompt);
            st.OutputVideoPath = vp;
            st.PreviewImagePath = pp;
            st.LastFramePath = lf;
            st.LastSeed = seed;
            File.WriteAllText(storyFile, JsonSerializer.Serialize(project, JsonPretty), Encoding.UTF8);
        }

        var clips = project.Stages.Select(s => s.OutputVideoPath!).ToList();
        var trims = project.Stages.Select((s, i) => i == 0 ? 0 : (s.RefMode is "prev_only" or "prev_to_anchor" ? 1 : 0)).ToList();
        string outMp4 = Path.Combine(HubConfig.StoriesRoot, $"mcp_story_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        await StoryClient.ConcatVideosAsync(clips, outMp4, trims);

        return JsonSerializer.Serialize(new
        {
            success = true,
            saved_to = storyFile,
            output_mp4 = outMp4,
            stages = project.Stages.Select(s => new { s.Index, s.OutputVideoPath, s.LastSeed })
        }, JsonPretty);
    }

    private static string ToolCreatePhotoStory(JsonElement args)
    {
        if (!args.TryGetProperty("stages", out var stagesEl) || stagesEl.ValueKind != JsonValueKind.Array || stagesEl.GetArrayLength() == 0)
            throw new ArgumentException("stages array must contain at least 1 stage.");

        var stages = new List<PhotoStoryStage>();
        int idx = 1;
        foreach (var stEl in stagesEl.EnumerateArray())
        {
            string p = stEl.TryGetProperty("prompt", out var pEl) ? pEl.GetString() ?? "" : "";
            bool ua = idx > 1 && (!stEl.TryGetProperty("use_anchor_ref", out var uaEl) || uaEl.GetBoolean());
            bool up = idx > 1 && stEl.TryGetProperty("use_prev_ref", out var upEl) && upEl.GetBoolean();
            stages.Add(new PhotoStoryStage { Index = idx++, Prompt = p.Trim(), UseAnchorRef = ua, UsePrevRef = up });
        }

        Directory.CreateDirectory(HubConfig.StoriesRoot);
        string file = Path.Combine(HubConfig.StoriesRoot, "photo_story.json");
        File.WriteAllText(file, JsonSerializer.Serialize(stages, JsonPretty), Encoding.UTF8);
        return JsonSerializer.Serialize(new { success = true, saved_to = file, stages_count = stages.Count }, JsonPretty);
    }

    private static async Task<string> ToolWebSearchAsync(JsonElement args)
    {
        string query = GetStr(args, "query") ?? throw new ArgumentException("Provide 'query'.");
        string? prev = GetStr(args, "previous_context");
        var res = await DesktopWebSearchService.SearchAsync(query, prev);
        return JsonSerializer.Serialize(new
        {
            provider = res.Provider,
            effective_query = res.EffectiveQuery,
            direct_answer = res.DirectAnswer,
            count = res.Results.Count,
            results = res.Results.Select(r => new
            {
                title = r.Title,
                url = r.Url,
                pub_date = r.PubDate,
                snippet = r.Snippet,
                excerpt = r.Excerpt
            })
        }, JsonPretty);
    }

    private static string ToolListNotes(JsonElement args)
    {
        HubConfig.Reload();
        string? q = GetStr(args, "search_query");
        string? tag = GetStr(args, "tag_filter");
        bool includeBody = GetBool(args, "include_body") ?? false;
        var notes = AssistantNotesService.ListNotes(q, tag);
        return JsonSerializer.Serialize(new
        {
            notes_dir = HubConfig.AssistantNotesDir,
            count = notes.Count,
            notes = notes.Select(n => new
            {
                file_name = n.FileName,
                file_path = n.FilePath,
                title = n.Title,
                tags = n.Tags,
                created = n.CreatedLocal,
                modified = n.ModifiedLocal,
                preview = n.Preview,
                body_markdown = includeBody ? n.BodyMarkdown : null
            })
        }, JsonPretty);
    }

    private static string ToolSaveNote(JsonElement args)
    {
        HubConfig.Reload();
        string title = GetStr(args, "title") ?? throw new ArgumentException("Provide 'title'.");
        string body = GetStr(args, "body_markdown") ?? throw new ArgumentException("Provide 'body_markdown'.");
        var tags = new List<string>();
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("tags", out var tEl) && tEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tEl.EnumerateArray())
            {
                string? s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s)) tags.Add(s.Trim());
            }
        }
        var saved = AssistantNotesService.SaveNote(title, body, tags);
        return JsonSerializer.Serialize(new
        {
            success = true,
            file_name = saved.FileName,
            file_path = saved.FilePath,
            title = saved.Title,
            tags = saved.Tags
        }, JsonPretty);
    }

    private static string ToolManageReminders(JsonElement args)
    {
        string action = (GetStr(args, "action") ?? "list").Trim().ToLowerInvariant();
        using var svc = new AssistantReminderService();
        if (action == "list")
        {
            var items = svc.GetActiveReminders();
            return JsonSerializer.Serialize(new { count = items.Count, reminders = items }, JsonPretty);
        }
        if (action == "add")
        {
            string text = GetStr(args, "text") ?? throw new ArgumentException("Provide 'text' for add.");
            double delayMin = GetDouble(args, "delay_minutes") ?? 10;
            var item = svc.AddReminder(text, DateTime.Now.AddMinutes(Math.Max(0.25, delayMin)));
            return JsonSerializer.Serialize(new { success = true, reminder = item }, JsonPretty);
        }
        if (action == "cancel")
        {
            string id = GetStr(args, "id") ?? throw new ArgumentException("Provide 'id' for cancel.");
            bool ok = svc.CancelReminder(id);
            return JsonSerializer.Serialize(new { success = ok, id }, JsonPretty);
        }
        throw new ArgumentException($"Unknown reminder action: {action}. Use 'list', 'add', or 'cancel'.");
    }

    private static async Task<string> ToolQueryHubKnowledgeAsync(JsonElement args)
    {
        string query = GetStr(args, "query") ?? throw new ArgumentException("Provide 'query'.");
        int topK = Math.Clamp(GetInt(args, "top_k") ?? 4, 1, 8);
        var hw = await DetectCurrentHardwareAsync();
        var hf = await HfClient.VerifyTokenAsync();
        var corpus = HubKnowledgeBase.BuildLiveKnowledgeBase(hw, hf.Connected, hf.Username);
        var hits = HubKnowledgeBase.Retrieve(query, corpus, topK);
        return JsonSerializer.Serialize(new
        {
            query,
            chunks = hits.Select(h => new
            {
                id = h.Chunk.Id,
                category = h.Chunk.Category,
                title = h.Chunk.Title,
                score = Math.Round(h.Score, 2),
                content = h.Chunk.Content
            })
        }, JsonPretty);
    }

    private static async Task<string> ToolInstallVoiceModuleAsync(JsonElement args)
    {
        string mod = (GetStr(args, "module") ?? "status").Trim().ToLowerInvariant();
        if (mod == "status")
        {
            return JsonSerializer.Serialize(new
            {
                sherpa_stt = SherpaDesktopSttEngine.GetStatus(),
                voice = LocalVoiceService.GetStatus()
            }, JsonPretty);
        }
        if (mod is "gigaam" or "gigaam-v2-ru")
        {
            await SherpaDesktopSttEngine.InstallRuntimeAndModelAsync("gigaam-v2-ru", msg => Console.Error.WriteLine($"[sherpa] {msg}"));
            return JsonSerializer.Serialize(new { success = true, module = "gigaam-v2-ru", sherpa_stt = SherpaDesktopSttEngine.GetStatus() }, JsonPretty);
        }
        if (mod is "parakeet" or "parakeet-tdt-v3")
        {
            await SherpaDesktopSttEngine.InstallRuntimeAndModelAsync("parakeet-tdt-v3", msg => Console.Error.WriteLine($"[sherpa] {msg}"));
            return JsonSerializer.Serialize(new { success = true, module = "parakeet-tdt-v3", sherpa_stt = SherpaDesktopSttEngine.GetStatus() }, JsonPretty);
        }
        using var voiceSvc = new LocalVoiceService();
        if (mod == "whisper")
        {
            await voiceSvc.InstallWhisperAsync(msg => Console.Error.WriteLine($"[whisper] {msg}"));
            return JsonSerializer.Serialize(new { success = true, module = "whisper", voice = LocalVoiceService.GetStatus() }, JsonPretty);
        }
        if (mod == "piper")
        {
            await voiceSvc.InstallPiperRuAsync(msg => Console.Error.WriteLine($"[piper] {msg}"));
            return JsonSerializer.Serialize(new { success = true, module = "piper", voice = LocalVoiceService.GetStatus() }, JsonPretty);
        }
        throw new ArgumentException("module must be 'status', 'gigaam', 'parakeet', 'whisper', or 'piper'.");
    }

    private static string ResolveDelegateSystemPrompt(string taskType, string? customOverride)
    {
        if (!string.IsNullOrWhiteSpace(customOverride))
            return customOverride.Trim();

        return taskType switch
        {
            "tests" => "You are a senior test engineer. Write clean, idiomatic, self-contained unit tests covering happy path and edge cases. Return concise code without fluff.",
            "refactor" => "You are a pragmatic refactoring assistant. Preserve exact behavior, improve clarity and safety, and output clean drop-in code.",
            "code_review" => "You are a strict code reviewer. List only concrete bugs, race conditions, security flaws, or missing edge cases with line references.",
            "summarize" => "Compress the provided file, diff, or log into concise, structured bullet points preserving exact error messages, symbols, file names, and numbers.",
            "extract" => "Extract the requested structured facts accurately. Output clean JSON or Markdown bullets without inventing missing fields.",
            "translate" => "Translate accurately while preserving code identifiers, technical terminology, and Markdown formatting.",
            "draft" => "Draft concise, publication-ready technical text (docs, release notes, commit messages) in the requested language.",
            _ => "You are a fast local coding subagent. Follow instructions strictly, be concise, and return directly usable output."
        };
    }

    private static async Task<string> ToolDelegateToLocalLlmAsync(JsonElement args)
    {
        string prompt = GetStr(args, "prompt") ?? throw new ArgumentException("Provide 'prompt' for delegate_to_local_llm.");
        string taskType = (GetStr(args, "task_type") ?? "general").Trim().ToLowerInvariant();
        string? context = GetStr(args, "context");
        string? customSystem = GetStr(args, "system_prompt");
        string? requestedModel = GetStr(args, "model_file");
        double temperature = Math.Clamp(GetDouble(args, "temperature") ?? 0.2, 0.0, 2.0);
        int maxTokens = Math.Clamp(GetInt(args, "max_tokens") ?? 2048, 64, 16384);
        bool autoStart = GetBool(args, "auto_start") ?? true;

        HubConfig.Reload();
        int port = HubConfig.Current.QwenPort;
        string endpointUrl;
        string modelFile;

        if (autoStart)
        {
            var ensured = await ServiceManager.EnsureLlmModelRunningAsync(
                requestedModel,
                msg => Console.Error.WriteLine($"[delegate] {msg}"));
            endpointUrl = ensured.EndpointUrl;
            modelFile = ensured.ModelFile;
        }
        else
        {
            var qwenSvc = ServiceManager.GetService("qwen");
            if (!await ServiceManager.IsRunningAsync(qwenSvc))
                throw new InvalidOperationException($"Локальный движок LLM на порту {port} остановлен. Передай auto_start=true или запусти его через manage_service(action='start', service='qwen').");
            endpointUrl = $"http://127.0.0.1:{port}/v1/chat/completions";
            modelFile = !string.IsNullOrWhiteSpace(requestedModel) ? Path.GetFileName(requestedModel.Trim()) : ServiceManager.GetActiveLlmFileName();
        }

        string modelId = Path.GetFileNameWithoutExtension(modelFile);
        string systemPrompt = ResolveDelegateSystemPrompt(taskType, customSystem);
        string userContent = string.IsNullOrWhiteSpace(context)
            ? prompt
            : $"{prompt}\n\n### CONTEXT\n{context}";

        var payload = new
        {
            model = modelId,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent }
            },
            temperature,
            max_tokens = maxTokens,
            stream = false
        };

        var sw = Stopwatch.StartNew();
        using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer local-hub");

        using var resp = await DelegateHttp.SendAsync(req);
        string respBody = await resp.Content.ReadAsStringAsync();
        sw.Stop();

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Local LLM HTTP {(int)resp.StatusCode}: {respBody}");

        using var doc = JsonDocument.Parse(respBody);
        var root = doc.RootElement;
        string rawContent = "";
        string reasoning = "";
        string returnedModel = root.TryGetProperty("model", out var mEl) ? (mEl.GetString() ?? modelId) : modelId;

        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var msg = choices[0].GetProperty("message");
            if (msg.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String)
                rawContent = cEl.GetString() ?? "";
            if (msg.TryGetProperty("reasoning_content", out var rEl) && rEl.ValueKind == JsonValueKind.String)
                reasoning = rEl.GetString() ?? "";
        }

        // Separate inline <think>...</think> blocks cleanly from the final answer
        var splitter = new ThinkTagStreamSplitter();
        var (t1, a1) = splitter.Push(rawContent);
        var (t2, a2) = splitter.Flush();
        string cleanReply = (a1 + a2).Trim();
        string inlineThink = (t1 + t2).Trim();
        if (string.IsNullOrWhiteSpace(reasoning) && !string.IsNullOrWhiteSpace(inlineThink))
            reasoning = inlineThink;

        int completionTokens = 0;
        if (root.TryGetProperty("usage", out var usage) && usage.TryGetProperty("completion_tokens", out var ctEl) && ctEl.TryGetInt32(out int ctVal))
            completionTokens = ctVal;

        double elapsedSec = Math.Max(0.01, sw.Elapsed.TotalSeconds);
        double tokPerSec = completionTokens > 0 ? Math.Round(completionTokens / elapsedSec, 1) : 0.0;

        return JsonSerializer.Serialize(new
        {
            ok = true,
            reply = cleanReply,
            reasoning,
            model = returnedModel,
            model_file = modelFile,
            engine = ServiceManager.ActiveLlmEngine,
            task_type = taskType,
            completion_tokens = completionTokens,
            tok_per_sec = tokPerSec,
            elapsed_ms = sw.ElapsedMilliseconds
        }, JsonPretty);
    }

    private static async Task<string> ToolGetEngineConnectionInfoAsync()
    {
        HubConfig.Reload();
        var cfg = HubConfig.Current;
        var qwenSvc = ServiceManager.GetService("qwen");
        bool running = await ServiceManager.IsRunningAsync(qwenSvc);
        string activeFile = ServiceManager.GetActiveLlmFileName();
        string activeModelId = Path.GetFileNameWithoutExtension(activeFile);

        var hw = await DetectCurrentHardwareAsync();
        bool strataSupported = RuntimeInstaller.EvaluateStrataHardwareSupport(hw).Supported;
        string plannedEngine = AiServiceManager.ResolveLlmEngineForModel(
            activeFile,
            cfg.LlmBackendMode,
            RuntimeInstaller.IsLlamaInstalled(),
            RuntimeInstaller.IsStrataInstalled(),
            strataSupported);

        var available = ServiceManager.GetAvailableLlmModels()
            .Select(m => new
            {
                file = m.FileName,
                model_id = Path.GetFileNameWithoutExtension(m.FileName),
                display_name = m.DisplayName
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            running,
            engine = running ? ServiceManager.ActiveLlmEngine : plannedEngine,
            planned_engine = plannedEngine,
            backend_mode = cfg.LlmBackendMode,
            openai_base_url = $"http://127.0.0.1:{cfg.QwenPort}/v1",
            anthropic_base_url = $"http://127.0.0.1:{cfg.QwenPort}",
            anthropic_messages_url = $"http://127.0.0.1:{cfg.QwenPort}/v1/messages",
            claude_bridge_url = $"http://127.0.0.1:{cfg.ClaudeBridgePort}",
            api_key = "local-hub",
            active_model_file = activeFile,
            active_model_id = activeModelId,
            available_models = available,
            engine_only_cli_flag = "LocalAIHub.exe --engine-only"
        }, JsonPretty);
    }

    private static async Task<string> ToolEnqueuePipelineTaskAsync(JsonElement args)
    {
        HubConfig.Reload();
        string repoPath = GetStr(args, "repo_path") ?? throw new ArgumentException("repo_path is required.");
        string featureSlug = GetStr(args, "feature_slug") ?? throw new ArgumentException("feature_slug is required.");
        string goal = GetStr(args, "goal") ?? "";
        string? specMd = GetStr(args, "spec_markdown");
        string? tasksMd = GetStr(args, "tasks_markdown");
        string? specDir = GetStr(args, "spec_dir");
        string? testCmd = GetStr(args, "test_command");
        bool pauseStage1 = GetBool(args, "pause_after_stage1") ?? true;
        bool useWorktree = GetBool(args, "use_worktree") ?? true;
        int maxFixCycles = GetInt(args, "max_fix_cycles") ?? 2;
        string initTemplate = GetStr(args, "init_template") ?? "auto";
        bool runNow = GetBool(args, "run_now") ?? false;
        bool hybrid = !string.IsNullOrWhiteSpace(specMd)
            || !string.IsNullOrWhiteSpace(tasksMd)
            || !string.IsNullOrWhiteSpace(specDir);

        var job = RalphPipelineService.EnqueueJob(
            repoPath: repoPath,
            featureSlug: featureSlug,
            goal: goal,
            hybridFromSpec: hybrid,
            externalSpecDir: specDir,
            inlineSpecMarkdown: specMd,
            inlineTasksMarkdown: tasksMd,
            pauseAfterStage1: pauseStage1,
            useWorktree: useWorktree,
            autoStartEngine: true,
            testCommand: testCmd,
            maxFixCycles: maxFixCycles,
            initTemplate: initTemplate);

        if (runNow)
        {
            var svc = new RalphPipelineService();
            string activeFile = ServiceManager.GetActiveLlmFileName();
            await svc.StartQueueLoopAsync(
                ensureEngineReadyAsync: async (_, _) => await ServiceManager.StartServiceAsync("qwen"),
                defaultModelId: activeFile,
                llmPort: HubConfig.Current.QwenPort);
            job = RalphPipelineService.LoadQueue().FirstOrDefault(j => j.Id == job.Id) ?? job;
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            job_id = job.Id,
            feature_slug = job.FeatureSlug,
            mode = job.HybridFromSpec ? "hybrid_stage2_to_4" : "full_stage1_to_4",
            stage = job.Stage,
            status = job.Status,
            repo_path = job.RepoPath,
            worktree_path = job.WorktreePath,
            branch = job.Branch,
            test_command = job.TestCommand,
            queue_path = RalphPipelineService.GetDefaultQueuePath(),
            note = runNow
                ? "Pipeline execution completed (check status/review)."
                : "Task added to Brazhnichenko Hub FIFO queue. Open the 'Конвейер' tab in Brazhnichenko Hub and press 'Запустить очередь' (or pass run_now=true)."
        }, JsonPretty);
    }

    private static string ToolGetPipelineStatus(JsonElement args)
    {
        string? filter = GetStr(args, "job_id");
        bool includeReview = GetBool(args, "include_review") ?? true;
        var jobs = RalphPipelineService.LoadQueue();
        if (!string.IsNullOrWhiteSpace(filter))
        {
            jobs = jobs.Where(j =>
                j.Id.Equals(filter, StringComparison.OrdinalIgnoreCase)
                || j.FeatureSlug.Equals(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var items = jobs.Select(j =>
        {
            string? reviewText = null;
            if (includeReview)
            {
                string root = !string.IsNullOrWhiteSpace(j.WorktreePath) ? j.WorktreePath : j.RepoPath;
                string revPath = Path.Combine(root, ".pipeline", "REVIEW.md");
                if (File.Exists(revPath))
                {
                    try { reviewText = File.ReadAllText(revPath, Encoding.UTF8); } catch { }
                }
            }
            return new
            {
                id = j.Id,
                feature_slug = j.FeatureSlug,
                mode = j.HybridFromSpec ? "hybrid" : "full",
                status = j.Status,
                stage = j.Stage,
                tasks_completed = j.TasksCompleted,
                tasks_total = j.TasksTotal,
                fix_cycles = j.FixCycles,
                max_fix_cycles = j.MaxFixCycles,
                current_subtask = j.CurrentSubtask,
                branch = j.Branch,
                worktree_path = j.WorktreePath,
                review_verdict = j.ReviewVerdict,
                error = j.Error,
                decode_tok_s = j.LastDecodeTokS,
                kv_reuse_pct = j.LastKvReusePct,
                mtp_accept_pct = j.LastMtpAcceptPct,
                updated_at_utc = j.UpdatedAtUtc,
                review_markdown = reviewText
            };
        }).ToArray();

        return JsonSerializer.Serialize(new
        {
            total = items.Length,
            queue_path = RalphPipelineService.GetDefaultQueuePath(),
            jobs = items
        }, JsonPretty);
    }

    private static JsonObject MakeResult(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result
    };

    private static JsonObject MakeError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };
}
