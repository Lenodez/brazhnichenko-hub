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
                    ["strata_effort"] = Str("Strata Qwen 4 reasoning effort preset: 'off', 'low', 'medium' (recommended — auto-enables Anti-Loop and disables Loop 2x), 'high', or 'xhigh'"),
                    ["strata_anti_loop"] = Bool("Enable Strata server-side anti-loop recovery, single-slot KV reuse, and optimal KV/VRAM tuning"),
                    ["strata_qwen4_loop"] = Bool("Enable Qwen 4 2-pass Looped Transformer adapter (147 MB; disables MTP drafter)"),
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
                "Create and save a multi-stage Photo Story (character anchor + sequential scenes) into Local AI Hub's photo_story.json, and optionally render all stages immediately via ComfyUI (run_now=true).",
                new JsonObject
                {
                    ["engine"] = Str("Photo engine when run_now=true: 'flux3' (default), 'zimage', or 'qwen21'"),
                    ["width"] = Int("Image width when run_now=true (default 1024)"),
                    ["height"] = Int("Image height when run_now=true (default 1024)"),
                    ["run_now"] = Bool("If true, immediately starts ComfyUI and renders all photo stages sequentially"),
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
                "Delegate a coding, unit-test, refactoring, code-review, vision/screenshot analysis, summarization, extraction, translation, or privacy-sensitive subtask to the local LLM running in Brazhnichenko Hub ($0/token, 100% offline, llama.cpp or Strata MoE). Supports Vision models when image_path or image_paths is passed. Automatically starts the local engine when auto_start=true.",
                new JsonObject
                {
                    ["prompt"] = Str("Clear, self-contained instruction for the local subagent"),
                    ["task_type"] = Str("Preset role: 'tests', 'refactor', 'code_review', 'summarize', 'extract', 'translate', 'draft', 'vision', or 'general' (default 'general')"),
                    ["context"] = Str("Optional source code, diff, log excerpt, or text to process"),
                    ["image_path"] = Str("Optional absolute path to a local image (.png/.jpg/.webp) for Vision analysis via local multimodal LLM"),
                    ["image_paths"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Optional list of local image paths for multi-image Vision analysis",
                        ["items"] = Str("Absolute local image path")
                    },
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

            Tool("manage_pipeline_task",
                "Control existing jobs in Brazhnichenko Hub's Ralph Pipeline FIFO queue: approve a WAIT_APPROVAL spec, resume a FAILED/NEEDS_HUMAN/STOPPED job from its current stage, mark a job STOPPED, remove a job, or clear finished jobs.",
                new JsonObject
                {
                    ["action"] = Str("'approve_or_resume', 'stop', 'remove', or 'clear_finished'"),
                    ["job_id"] = Str("Job ID or feature slug (required for approve_or_resume and remove; optional for stop)"),
                    ["reset_fix_cycles"] = Bool("Reset QA/Review fix cycle counter on approve_or_resume (default true)"),
                    ["run_now"] = Bool("If true on approve_or_resume, executes the queue immediately in this call; if false (default), marks QUEUED for Hub auto-runner")
                },
                ["action"]),

            Tool("generate_photo",
                "Generate a single local image via ComfyUI (FLUX 3 Klein, Z-Image Turbo, or Qwen-Image 2.1) with optional reference image and automatic GPU switching. Saves generation metadata sidecar and returns output file path and seed.",
                new JsonObject
                {
                    ["prompt"] = Str("English image prompt"),
                    ["engine"] = Str("Photo engine: 'flux3' (default), 'zimage', or 'qwen21'"),
                    ["width"] = Int("Image width in pixels (default 1024)"),
                    ["height"] = Int("Image height in pixels (default 1024)"),
                    ["ref_image_path"] = Str("Optional local reference image path (character/composition anchor for flux3/qwen21)"),
                    ["seed"] = Int("Optional fixed seed (omit for random)"),
                    ["auto_start"] = Bool("Automatically switch GPU and start ComfyUI if stopped (default true)")
                },
                ["prompt"]),

            Tool("generate_video",
                "Generate a single local video clip (.mp4) via ComfyUI (Wan 2.2 14B FP8 / GGUF Q4 / Q6 or LTX-2.5 22B with audio) with optional starting image (I2V) and automatic GPU switching.",
                new JsonObject
                {
                    ["prompt"] = Str("English video prompt describing motion and scene"),
                    ["engine"] = Str("Video engine: 'wan14b_fp8', 'wan14b' (GGUF Q4), 'wan14b_q6', or 'ltx25' (defaults to Hub default_video_engine)"),
                    ["start_image_path"] = Str("Optional local image path for Image-to-Video (I2V)"),
                    ["negative_prompt"] = Str("Optional English negative prompt"),
                    ["width"] = Int("Video width in pixels (default 832)"),
                    ["height"] = Int("Video height in pixels (default 480)"),
                    ["duration_sec"] = Int("Clip duration in seconds: 3, 4, or 5 (default 4)"),
                    ["seed"] = Int("Optional fixed seed (omit for random)"),
                    ["auto_start"] = Bool("Automatically switch GPU and start ComfyUI if stopped (default true)")
                },
                ["prompt"]),

            Tool("manage_gallery",
                "List, inspect generation metadata (prompt/seed/engine), or delete generated photos and videos inside Brazhnichenko Hub's sandboxed media output folders.",
                new JsonObject
                {
                    ["action"] = Str("'list', 'inspect', or 'delete'"),
                    ["kind"] = Str("Filter for list: 'all' (default), 'photo', or 'video'"),
                    ["limit"] = Int("Max items to return for list (default 20, max 100)"),
                    ["file_path"] = Str("Absolute file path inside Hub's ComfyUI output or Stories directory (required for inspect/delete)")
                },
                ["action"]),

            Tool("transcribe_audio",
                "Transcribe a local audio file (.wav, .mp3, .ogg, .m4a, .flac) 100% offline using Brazhnichenko Hub's installed STT engine (Sherpa-ONNX GigaAM v2 RU / Parakeet v3 or whisper.cpp).",
                new JsonObject
                {
                    ["audio_path"] = Str("Absolute path to a local audio file"),
                    ["model"] = Str("Optional STT engine: 'auto' (default), 'gigaam-v2-ru', 'parakeet-tdt-v3', or 'whisper'"),
                    ["language"] = Str("Optional language hint for whisper (e.g. 'ru', 'en', 'auto')")
                },
                ["audio_path"]),

            Tool("synthesize_speech",
                "Synthesize speech to an offline .wav file using Brazhnichenko Hub's local TTS (Piper HD Russian or OS native fallback).",
                new JsonObject
                {
                    ["text"] = Str("Text to speak"),
                    ["voice"] = Str("Optional voice name or id substring (e.g. 'piper', 'irina', 'denis', 'dmitri'); omit for best installed voice"),
                    ["rate"] = Num("Optional speech rate adjustment (-4.0 to +4.0, default 0)"),
                    ["output_path"] = Str("Optional destination .wav path (defaults to Hub's voice output directory)")
                },
                ["text"]),

            Tool("delete_model",
                "Safely delete an installed model bundle from the catalog (preserving files shared with other installed models) OR delete a single model file inside the LLM models folder. Supports dry_run preview; requires confirm=true to delete.",
                new JsonObject
                {
                    ["catalog_id"] = Str("Catalog model ID from list_recommended_models (e.g. 'llm-qwen4-35b-a3b-strata-compact', 'video-wan22-gguf-q4')"),
                    ["file_name"] = Str("Alternatively, exact filename inside Hub's LLM models folder (no directory separators)"),
                    ["dry_run"] = Bool("If true, returns deletable files and reclaimable GB without deleting anything"),
                    ["confirm"] = Bool("Must be true to actually delete files on disk")
                }),

            Tool("get_service_logs",
                "Read the trailing log lines from Brazhnichenko Hub's local AI engines (Strata server/engine, llama.cpp, or ComfyUI) for diagnostics.",
                new JsonObject
                {
                    ["service"] = Str("'strata', 'strata_engine', 'llama', 'comfyui', or 'all' (default 'all')"),
                    ["lines"] = Int("Number of trailing lines per log (default 80, max 400)")
                }),

            Tool("manage_harnesses",
                "Inspect, connect, or disconnect external coding harnesses for Brazhnichenko Hub MCP (Claude Code CLI, Cursor, Codex CLI, Windsurf, VS Code, Antigravity, Claude Desktop, FreeHand) or local LLM endpoints (pi, OpenCode, Aider, Continue, Goose, FreeHand).",
                new JsonObject
                {
                    ["action"] = Str("'status', 'connect_mcp', 'disconnect_mcp', 'connect_model', or 'disconnect_model'"),
                    ["harness_id"] = Str("Harness ID (required for connect/disconnect actions, e.g. 'claude_code', 'freehand', 'pi', 'opencode')")
                },
                ["action"]),

            Tool("delete_note",
                "Delete a single Markdown note (.md) inside Brazhnichenko Hub's sandboxed Assistant Notes directory.",
                new JsonObject
                {
                    ["file_name"] = Str("Filename of the note inside the Notes directory (e.g. 'meeting.md')")
                },
                ["file_name"]),

            Tool("list_chat_sessions",
                "List or inspect local chat sessions stored in Brazhnichenko Hub's chat_sessions.json.",
                new JsonObject
                {
                    ["search_query"] = Str("Optional keyword filter across chat titles and message content"),
                    ["session_id"] = Str("Optional session ID to return full message history for one session"),
                    ["limit"] = Int("Max sessions to list (default 15, max 60)")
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
                "create_photo_story_pipeline" => await ToolCreatePhotoStoryAsync(args),
                "web_search" => await ToolWebSearchAsync(args),
                "list_notes" => ToolListNotes(args),
                "save_note" => ToolSaveNote(args),
                "delete_note" => ToolDeleteNote(args),
                "manage_reminders" => ToolManageReminders(args),
                "query_hub_knowledge" => await ToolQueryHubKnowledgeAsync(args),
                "install_voice_module" => await ToolInstallVoiceModuleAsync(args),
                "transcribe_audio" => await ToolTranscribeAudioAsync(args),
                "synthesize_speech" => await ToolSynthesizeSpeechAsync(args),
                "delegate_to_local_llm" => await ToolDelegateToLocalLlmAsync(args),
                "get_engine_connection_info" => await ToolGetEngineConnectionInfoAsync(),
                "enqueue_pipeline_task" => await ToolEnqueuePipelineTaskAsync(args),
                "get_pipeline_status" => ToolGetPipelineStatus(args),
                "manage_pipeline_task" => await ToolManagePipelineTaskAsync(args),
                "generate_photo" => await ToolGeneratePhotoAsync(args),
                "generate_video" => await ToolGenerateVideoAsync(args),
                "manage_gallery" => ToolManageGallery(args),
                "delete_model" => ToolDeleteModel(args),
                "get_service_logs" => ToolGetServiceLogs(args),
                "manage_harnesses" => await ToolManageHarnessesAsync(args),
                "list_chat_sessions" => ToolListChatSessions(args),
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
        if (GetStr(args, "strata_effort") is string se && se.Trim().ToLowerInvariant() is "off" or "low" or "medium" or "high" or "xhigh")
            AiServiceManager.ApplyStrataEffortPreset(cfg, se);
        if (GetBool(args, "strata_anti_loop") is bool sal)
            cfg.StrataAntiLoop = sal;
        if (GetBool(args, "strata_qwen4_loop") is bool sql)
            cfg.StrataQwen4Loop = sql;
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

    private static async Task<string> ToolCreatePhotoStoryAsync(JsonElement args)
    {
        if (!args.TryGetProperty("stages", out var stagesEl) || stagesEl.ValueKind != JsonValueKind.Array || stagesEl.GetArrayLength() == 0)
            throw new ArgumentException("stages array must contain at least 1 stage.");

        string engine = GetStr(args, "engine") ?? HubConfig.Current.DefaultPhotoEngine;
        int w = Math.Clamp(GetInt(args, "width") ?? 1024, 256, 2048);
        int h = Math.Clamp(GetInt(args, "height") ?? 1024, 256, 2048);
        bool runNow = GetBool(args, "run_now") ?? false;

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

        if (!runNow)
        {
            return JsonSerializer.Serialize(new
            {
                success = true,
                saved_to = file,
                stages_count = stages.Count,
                note = "Photo Story saved! Pass run_now=true to render all stages immediately via ComfyUI."
            }, JsonPretty);
        }

        await ServiceManager.SwitchAndStartAsync("comfyui", msg => Console.Error.WriteLine($"[comfy] {msg}"));
        for (int i = 0; i < stages.Count; i++)
        {
            var st = stages[i];
            string? anchor = i > 0 && st.UseAnchorRef ? stages[0].OutputImagePath : null;
            string? prev = i > 0 && st.UsePrevRef ? stages[i - 1].OutputImagePath : null;
            var (outPath, seed) = await StoryClient.GeneratePhotoStageAsync(
                engine, st.Prompt, w, h, anchor, prev, $"stories/mcp_photo_stage_{i + 1}");
            st.OutputImagePath = outPath;
            st.LastSeed = seed;
            GenerationMetadataService.Save(outPath, new GenerationMetadata
            {
                Kind = "photo", Prompt = st.Prompt, Engine = engine, Size = $"{w}x{h}", Seed = seed, RefImagePath = anchor ?? prev
            });
            File.WriteAllText(file, JsonSerializer.Serialize(stages, JsonPretty), Encoding.UTF8);
        }

        return JsonSerializer.Serialize(new
        {
            success = true,
            saved_to = file,
            engine,
            stages = stages.Select(s => new { s.Index, s.OutputImagePath, s.LastSeed })
        }, JsonPretty);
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
            "vision" => "You are a precise visual analyst. Inspect the provided image(s) carefully and report concrete details, text, layout issues, or answers without hallucinating.",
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
        string userText = string.IsNullOrWhiteSpace(context)
            ? prompt
            : $"{prompt}\n\n### CONTEXT\n{context}";

        var imagePaths = new List<string>();
        if (GetStr(args, "image_path") is string singleImg && !string.IsNullOrWhiteSpace(singleImg))
            imagePaths.Add(singleImg.Trim());
        if (args.TryGetProperty("image_paths", out var imgsEl) && imgsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in imgsEl.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                    imagePaths.Add(el.GetString()!.Trim());
            }
        }

        object userContentPayload;
        if (imagePaths.Count > 0)
        {
            var parts = new List<object> { new { type = "text", text = userText } };
            foreach (string imgPath in imagePaths.Distinct(StringComparer.OrdinalIgnoreCase).Take(6))
            {
                if (!File.Exists(imgPath))
                    throw new FileNotFoundException($"Изображение не найдено: {imgPath}");
                string? dataUrl = ChatSessionService.BuildImageDataUrl(imgPath);
                if (string.IsNullOrWhiteSpace(dataUrl))
                    throw new InvalidOperationException($"Не удалось закодировать изображение: {imgPath}");
                parts.Add(new { type = "image_url", image_url = new { url = dataUrl } });
            }
            userContentPayload = parts;
        }
        else
        {
            userContentPayload = userText;
        }

        var payload = new
        {
            model = modelId,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContentPayload }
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

    // ==================== NEW MCP TOOLS (#24 - #34) ====================

    private static async Task<string> ToolManagePipelineTaskAsync(JsonElement args)
    {
        string action = (GetStr(args, "action") ?? "").Trim().ToLowerInvariant();
        string? jobIdOrSlug = GetStr(args, "job_id");
        bool resetFixCycles = GetBool(args, "reset_fix_cycles") ?? true;
        bool runNow = GetBool(args, "run_now") ?? false;

        var svc = new RalphPipelineService();
        if (action == "clear_finished")
        {
            int removed = svc.ClearFinishedJobs();
            return JsonSerializer.Serialize(new { ok = true, action, removed }, JsonPretty);
        }

        var jobs = RalphPipelineService.LoadQueue();
        RalphQueueJob? target = !string.IsNullOrWhiteSpace(jobIdOrSlug)
            ? jobs.FirstOrDefault(j =>
                j.Id.Equals(jobIdOrSlug, StringComparison.OrdinalIgnoreCase)
                || j.FeatureSlug.Equals(jobIdOrSlug, StringComparison.OrdinalIgnoreCase))
            : (action == "stop" ? jobs.FirstOrDefault(j => j.Status == "RUNNING") : null);

        if (target is null)
            throw new ArgumentException($"Задача конвейера не найдена: '{jobIdOrSlug ?? "(active)"}'.");

        if (action == "approve_or_resume")
        {
            bool ok = svc.ApproveOrResumeJob(target.Id, resetFixCycles: resetFixCycles);
            if (!ok)
                return JsonSerializer.Serialize(new { ok = false, job_id = target.Id, status = target.Status, message = $"Нельзя возобновить задачу в статусе '{target.Status}'." }, JsonPretty);

            if (runNow)
            {
                string activeFile = ServiceManager.GetActiveLlmFileName();
                await svc.StartQueueLoopAsync(
                    ensureEngineReadyAsync: async (_, _) => await ServiceManager.StartServiceAsync("qwen"),
                    defaultModelId: activeFile,
                    llmPort: HubConfig.Current.QwenPort);
            }

            var updated = RalphPipelineService.LoadQueue().FirstOrDefault(j => j.Id == target.Id) ?? target;
            return JsonSerializer.Serialize(new
            {
                ok = true,
                action,
                job_id = updated.Id,
                feature_slug = updated.FeatureSlug,
                stage = updated.Stage,
                status = updated.Status,
                note = runNow ? "Выполнение завершено." : "Задача переведена в QUEUED — открытый Хаб подхватит её автоматически."
            }, JsonPretty);
        }

        if (action == "stop")
        {
            target.Status = "STOPPED";
            target.CurrentSubtask = "Остановлено через MCP";
            target.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
            RalphPipelineService.SaveQueue(jobs);
            return JsonSerializer.Serialize(new { ok = true, action, job_id = target.Id, feature_slug = target.FeatureSlug, status = target.Status }, JsonPretty);
        }

        if (action == "remove")
        {
            bool removed = svc.RemoveJob(target.Id);
            return JsonSerializer.Serialize(new { ok = removed, action, job_id = target.Id, feature_slug = target.FeatureSlug }, JsonPretty);
        }

        throw new ArgumentException("action must be 'approve_or_resume', 'stop', 'remove', or 'clear_finished'.");
    }

    private static async Task<string> ToolGeneratePhotoAsync(JsonElement args)
    {
        string prompt = GetStr(args, "prompt") ?? throw new ArgumentException("Provide 'prompt'.");
        string engine = (GetStr(args, "engine") ?? HubConfig.Current.DefaultPhotoEngine).Trim().ToLowerInvariant();
        if (engine is not ("flux3" or "zimage" or "qwen21"))
            throw new ArgumentException("engine must be 'flux3', 'zimage', or 'qwen21'.");
        int w = Math.Clamp(GetInt(args, "width") ?? 1024, 256, 2048);
        int h = Math.Clamp(GetInt(args, "height") ?? 1024, 256, 2048);
        string? refImg = GetStr(args, "ref_image_path");
        if (!string.IsNullOrWhiteSpace(refImg) && !File.Exists(refImg))
            throw new FileNotFoundException($"Референсное изображение не найдено: {refImg}");
        long? seedArg = GetInt(args, "seed") is int s && s > 0 ? s : null;
        bool autoStart = GetBool(args, "auto_start") ?? true;

        if (autoStart)
            await ServiceManager.SwitchAndStartAsync("comfyui", msg => Console.Error.WriteLine($"[comfy] {msg}"));

        var (outPath, seed) = await StoryClient.GeneratePhotoStageAsync(
            engine, prompt, w, h, refImg, null, "mcp/photo",
            onStatus: msg => Console.Error.WriteLine($"[photo] {msg}"),
            fixedSeed: seedArg);

        GenerationMetadataService.Save(outPath, new GenerationMetadata
        {
            Kind = "photo", Prompt = prompt, Engine = engine, Size = $"{w}x{h}", Seed = seed, RefImagePath = refImg
        });

        return JsonSerializer.Serialize(new
        {
            ok = true,
            output_path = outPath,
            engine,
            width = w,
            height = h,
            seed
        }, JsonPretty);
    }

    private static async Task<string> ToolGenerateVideoAsync(JsonElement args)
    {
        string prompt = GetStr(args, "prompt") ?? throw new ArgumentException("Provide 'prompt'.");
        string engine = (GetStr(args, "engine") ?? HubConfig.Current.DefaultVideoEngine).Trim().ToLowerInvariant();
        if (engine is not ("wan14b_fp8" or "wan14b" or "wan14b_q6" or "ltx25"))
            throw new ArgumentException("engine must be 'wan14b_fp8', 'wan14b', 'wan14b_q6', or 'ltx25'.");
        string? startImg = GetStr(args, "start_image_path");
        if (!string.IsNullOrWhiteSpace(startImg) && !File.Exists(startImg))
            throw new FileNotFoundException($"Стартовое изображение не найдено: {startImg}");
        string? negPrompt = GetStr(args, "negative_prompt");
        int w = Math.Clamp(GetInt(args, "width") ?? 832, 256, 1280);
        int h = Math.Clamp(GetInt(args, "height") ?? 480, 256, 1280);
        int dur = Math.Clamp(GetInt(args, "duration_sec") ?? 4, 2, 6);
        long? seedArg = GetInt(args, "seed") is int s && s > 0 ? s : null;
        bool autoStart = GetBool(args, "auto_start") ?? true;

        if (autoStart)
            await ServiceManager.SwitchAndStartAsync("comfyui", msg => Console.Error.WriteLine($"[comfy] {msg}"));

        string framesDir = Path.Combine(HubConfig.StoriesRoot, "video_frames");
        Directory.CreateDirectory(framesDir);
        var (videoPath, previewPath, lastFramePath, seed) = await StoryClient.GenerateVideoStageAsync(
            engine, prompt, w, h, dur, startImg, null, "prev_only",
            "mcp/video", framesDir,
            onStatus: msg => Console.Error.WriteLine($"[video] {msg}"),
            fixedSeed: seedArg,
            negativePrompt: negPrompt);

        GenerationMetadataService.Save(videoPath, new GenerationMetadata
        {
            Kind = "video", Prompt = prompt, Engine = engine, Size = $"{w}x{h}", Seed = seed, DurationSec = dur, RefImagePath = startImg
        });

        return JsonSerializer.Serialize(new
        {
            ok = true,
            output_path = videoPath,
            preview_path = previewPath,
            last_frame_path = lastFramePath,
            engine,
            width = w,
            height = h,
            duration_sec = dur,
            seed
        }, JsonPretty);
    }

    private static bool IsInsideAllowedGalleryRoot(string fullPath)
    {
        string normalized = Path.GetFullPath(fullPath);
        string[] allowedRoots = [HubConfig.ComfyOutputDir, HubConfig.StoriesRoot];
        foreach (string root in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalized.StartsWith(normRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string ToolManageGallery(JsonElement args)
    {
        string action = (GetStr(args, "action") ?? "list").Trim().ToLowerInvariant();
        if (action == "list")
        {
            string kind = (GetStr(args, "kind") ?? "all").Trim().ToLowerInvariant();
            int limit = Math.Clamp(GetInt(args, "limit") ?? 20, 1, 100);
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".mp4", ".webm" };
            var items = new List<FileInfo>();
            foreach (string dir in new[] { HubConfig.ComfyOutputDir, HubConfig.StoriesRoot })
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(f);
                        if (!exts.Contains(ext)) continue;
                        bool isVideo = ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || ext.Equals(".webm", StringComparison.OrdinalIgnoreCase);
                        if (kind == "photo" && isVideo) continue;
                        if (kind == "video" && !isVideo) continue;
                        items.Add(new FileInfo(f));
                    }
                }
                catch { }
            }

            var top = items.OrderByDescending(f => f.LastWriteTimeUtc).Take(limit).Select(fi =>
            {
                var meta = GenerationMetadataService.TryRead(fi.FullName);
                bool isVideo = fi.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || fi.Extension.Equals(".webm", StringComparison.OrdinalIgnoreCase);
                return new
                {
                    path = fi.FullName,
                    name = fi.Name,
                    kind = isVideo ? "video" : "photo",
                    size_mb = Math.Round(fi.Length / 1048576.0, 2),
                    modified_utc = fi.LastWriteTimeUtc,
                    engine = meta?.Engine,
                    seed = meta?.Seed,
                    size = meta?.Size,
                    prompt = meta?.Prompt
                };
            }).ToArray();

            return JsonSerializer.Serialize(new { total_shown = top.Length, total_found = items.Count, items = top }, JsonPretty);
        }

        string filePath = GetStr(args, "file_path") ?? throw new ArgumentException("Provide 'file_path' for inspect/delete.");
        string full = Path.GetFullPath(filePath);
        if (!IsInsideAllowedGalleryRoot(full))
            throw new UnauthorizedAccessException("Доступ к файлам вне песочницы Галереи (ComfyUI output / Stories) запрещён.");
        if (!File.Exists(full))
            throw new FileNotFoundException($"Медиафайл не найден: {full}");

        if (action == "inspect")
        {
            var fi = new FileInfo(full);
            var meta = GenerationMetadataService.TryRead(full);
            return JsonSerializer.Serialize(new
            {
                path = full,
                name = fi.Name,
                size_bytes = fi.Length,
                modified_utc = fi.LastWriteTimeUtc,
                metadata = meta
            }, JsonPretty);
        }

        if (action == "delete")
        {
            File.Delete(full);
            GenerationMetadataService.DeleteSidecarIfExists(full);
            return JsonSerializer.Serialize(new { ok = true, deleted = full }, JsonPretty);
        }

        throw new ArgumentException("action must be 'list', 'inspect', or 'delete'.");
    }

    private static float[]? TryReadPcm16MonoWav16k(string wavPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(wavPath);
            if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
                return null;
            int channels = 0, sampleRate = 0, bitsPerSample = 0;
            int pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
                pos += 8;
                if (chunkSize < 0 || pos + chunkSize > bytes.Length) break;
                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    int audioFmt = BitConverter.ToInt16(bytes, pos);
                    channels = BitConverter.ToInt16(bytes, pos + 2);
                    sampleRate = BitConverter.ToInt32(bytes, pos + 4);
                    bitsPerSample = BitConverter.ToInt16(bytes, pos + 14);
                    if (audioFmt != 1) return null;
                }
                else if (chunkId == "data" && bitsPerSample == 16 && channels >= 1 && sampleRate > 0)
                {
                    int totalFrames = chunkSize / (2 * channels);
                    var mono = new float[totalFrames];
                    for (int i = 0; i < totalFrames; i++)
                    {
                        float sum = 0;
                        int frameOff = pos + i * 2 * channels;
                        for (int c = 0; c < channels; c++)
                            sum += BitConverter.ToInt16(bytes, frameOff + c * 2) / 32768f;
                        mono[i] = sum / channels;
                    }
                    if (sampleRate == 16000) return mono;
                    // Linear resample to 16 kHz for Sherpa-ONNX
                    int outLen = (int)Math.Max(1, Math.Round(totalFrames * (16000.0 / sampleRate)));
                    var resampled = new float[outLen];
                    double step = (double)sampleRate / 16000.0;
                    for (int i = 0; i < outLen; i++)
                    {
                        double src = i * step;
                        int idx0 = Math.Min((int)src, totalFrames - 1);
                        int idx1 = Math.Min(idx0 + 1, totalFrames - 1);
                        float frac = (float)(src - idx0);
                        resampled[i] = mono[idx0] * (1f - frac) + mono[idx1] * frac;
                    }
                    return resampled;
                }
                pos += chunkSize + (chunkSize % 2);
            }
        }
        catch { }
        return null;
    }

    private static async Task<string> ToolTranscribeAudioAsync(JsonElement args)
    {
        string audioPath = GetStr(args, "audio_path") ?? throw new ArgumentException("Provide 'audio_path'.");
        if (!File.Exists(audioPath))
            throw new FileNotFoundException($"Аудиофайл не найден: {audioPath}");
        string model = (GetStr(args, "model") ?? "auto").Trim().ToLowerInvariant();
        string lang = (GetStr(args, "language") ?? "auto").Trim().ToLowerInvariant();

        string wavPath = audioPath;
        string? tempWav = null;
        try
        {
            if (!audioPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                tempWav = Path.Combine(Path.GetTempPath(), $"hub_mcp_stt_{Guid.NewGuid():N}.wav");
                var (rc, _, err) = await RalphPipelineService.RunProcessAsync(
                    "ffmpeg", ["-y", "-i", audioPath, "-ac", "1", "-ar", "16000", "-sample_fmt", "s16", tempWav],
                    Path.GetTempPath(), timeoutSec: 60);
                if (rc != 0 || !File.Exists(tempWav))
                    throw new InvalidOperationException($"Не удалось конвертировать аудио через ffmpeg (убедись, что ffmpeg в PATH или передай .wav): {err.Trim()}");
                wavPath = tempWav;
            }

            var sw = Stopwatch.StartNew();
            bool wantSherpa = model is "gigaam-v2-ru" or "parakeet-tdt-v3"
                || (model == "auto" && OperatingSystem.IsWindows() && SherpaDesktopSttEngine.IsRuntimeDllReady()
                    && (SherpaDesktopSttEngine.IsModelInstalled("gigaam-v2-ru") || SherpaDesktopSttEngine.IsModelInstalled("parakeet-tdt-v3")));

            if (wantSherpa)
            {
                float[]? samples = TryReadPcm16MonoWav16k(wavPath);
                if (samples is not null && samples.Length > 0)
                {
                    string? pref = model == "auto" ? HubConfig.Current.DesktopSttModel : model;
                    var (text, decodeMs, label) = await SherpaDesktopSttEngine.TranscribeSamplesAsync(samples, pref);
                    sw.Stop();
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        text,
                        engine = label,
                        decode_ms = decodeMs,
                        elapsed_sec = Math.Round(sw.Elapsed.TotalSeconds, 2)
                    }, JsonPretty);
                }
            }

            using var voiceSvc = new LocalVoiceService();
            string whisperText = await voiceSvc.TranscribeWavAsync(wavPath, lang);
            sw.Stop();
            return JsonSerializer.Serialize(new
            {
                ok = true,
                text = whisperText,
                engine = "whisper.cpp",
                elapsed_sec = Math.Round(sw.Elapsed.TotalSeconds, 2)
            }, JsonPretty);
        }
        finally
        {
            if (tempWav is not null)
            {
                try { File.Delete(tempWav); } catch { }
            }
        }
    }

    private static async Task<string> ToolSynthesizeSpeechAsync(JsonElement args)
    {
        string text = GetStr(args, "text") ?? throw new ArgumentException("Provide 'text'.");
        string? voiceHint = GetStr(args, "voice");
        double rate = Math.Clamp(GetDouble(args, "rate") ?? 0.0, -4.0, 4.0);
        string? outPath = GetStr(args, "output_path");

        var voices = LocalVoiceService.GetAvailableTtsVoices();
        if (voices.Count == 0)
            throw new InvalidOperationException("Нет доступных локальных голосов TTS. Установи Piper через install_voice_module(module='piper').");

        TtsVoiceOption chosen = !string.IsNullOrWhiteSpace(voiceHint)
            ? voices.FirstOrDefault(v =>
                v.Id.Contains(voiceHint, StringComparison.OrdinalIgnoreCase)
                || v.DisplayName.Contains(voiceHint, StringComparison.OrdinalIgnoreCase)) ?? voices[0]
            : voices[0];

        using var voiceSvc = new LocalVoiceService();
        string wavPath = await voiceSvc.SynthesizeToWavAsync(text, chosen, rate);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string fullDest = Path.GetFullPath(outPath);
            string? dir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(wavPath, fullDest, overwrite: true);
            wavPath = fullDest;
        }

        return JsonSerializer.Serialize(new
        {
            ok = true,
            output_path = wavPath,
            voice = chosen.DisplayName,
            voice_id = chosen.Id,
            size_bytes = new FileInfo(wavPath).Length
        }, JsonPretty);
    }

    private static string ToolDeleteModel(JsonElement args)
    {
        string? catalogId = GetStr(args, "catalog_id");
        string? fileName = GetStr(args, "file_name");
        bool dryRun = GetBool(args, "dry_run") ?? false;
        bool confirm = GetBool(args, "confirm") ?? false;

        if (!string.IsNullOrWhiteSpace(catalogId))
        {
            var spec = ModelCatalog.All.FirstOrDefault(m => m.Id.Equals(catalogId, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Неизвестный catalog_id: {catalogId}");
            var (filesToDelete, reclaimGb, sharedKept) = ModelCatalog.GetDeletableFiles(spec);
            if (dryRun || !confirm)
            {
                return JsonSerializer.Serialize(new
                {
                    dry_run = true,
                    catalog_id = spec.Id,
                    name = spec.Name,
                    deletable_files = filesToDelete,
                    reclaim_gb = Math.Round(reclaimGb, 2),
                    shared_files_kept = sharedKept,
                    note = confirm ? "Dry run complete." : "Pass confirm=true (and dry_run=false) to actually delete these files."
                }, JsonPretty);
            }

            int deletedCount = 0;
            foreach (string path in filesToDelete)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    deletedCount++;
                }
            }
            return JsonSerializer.Serialize(new
            {
                ok = true,
                catalog_id = spec.Id,
                deleted_files = deletedCount,
                reclaimed_gb = Math.Round(reclaimGb, 2),
                shared_files_kept = sharedKept
            }, JsonPretty);
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            string safeName = Path.GetFileName(fileName.Trim());
            if (!string.Equals(safeName, fileName.Trim(), StringComparison.Ordinal))
                throw new UnauthorizedAccessException("file_name должен содержать только имя файла без пути.");
            string full = Path.Combine(HubConfig.LlmModelsDir, safeName);
            if (!File.Exists(full))
                throw new FileNotFoundException($"Файл модели не найден: {full}");

            double gb = Math.Round(new FileInfo(full).Length / 1073741824.0, 2);
            if (dryRun || !confirm)
            {
                return JsonSerializer.Serialize(new
                {
                    dry_run = true,
                    file_path = full,
                    reclaim_gb = gb,
                    note = "Pass confirm=true (and dry_run=false) to delete."
                }, JsonPretty);
            }
            File.Delete(full);
            return JsonSerializer.Serialize(new { ok = true, deleted = full, reclaimed_gb = gb }, JsonPretty);
        }

        throw new ArgumentException("Provide either 'catalog_id' or 'file_name'.");
    }

    private static string ReadTailLines(string path, int maxLines)
    {
        if (!File.Exists(path)) return "(файл лога отсутствует)";
        try
        {
            string raw = HubConfig.ReadAllTextShared(path) ?? "";
            var all = raw.Replace("\r\n", "\n").Split('\n');
            int skip = Math.Max(0, all.Length - maxLines);
            return string.Join('\n', all.Skip(skip)).Trim();
        }
        catch (Exception ex)
        {
            return $"(ошибка чтения лога: {ex.Message})";
        }
    }

    private static string ToolGetServiceLogs(JsonElement args)
    {
        string service = (GetStr(args, "service") ?? "all").Trim().ToLowerInvariant();
        int lines = Math.Clamp(GetInt(args, "lines") ?? 80, 5, 400);
        var logs = new Dictionary<string, object>();

        if (service is "strata" or "all")
        {
            logs["strata_out"] = ReadTailLines(Path.Combine(HubConfig.LlmLogsDir, "strata.out.log"), lines);
            logs["strata_err"] = ReadTailLines(Path.Combine(HubConfig.LlmLogsDir, "strata.err.log"), lines);
        }
        if (service is "strata_engine" or "strata" or "all")
        {
            string launchDir = AiServiceManager.GetStrataLaunchDir();
            if (Directory.Exists(launchDir))
            {
                var latest = Directory.EnumerateFiles(launchDir, "*.engine.log")
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(fi => fi.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest is not null)
                    logs[$"strata_engine ({latest.Name})"] = ReadTailLines(latest.FullName, lines);
            }
        }
        if (service is "llama" or "all")
        {
            logs["llama_out"] = ReadTailLines(Path.Combine(HubConfig.LlmLogsDir, "llama.out.log"), lines);
            logs["llama_err"] = ReadTailLines(Path.Combine(HubConfig.LlmLogsDir, "llama.err.log"), lines);
        }
        if (service is "comfyui" or "comfy" or "all")
        {
            logs["comfyui_out"] = ReadTailLines(Path.Combine(HubConfig.MediaLogsDir, "comfyui.out.log"), lines);
            logs["comfyui_err"] = ReadTailLines(Path.Combine(HubConfig.MediaLogsDir, "comfyui.err.log"), lines);
        }

        return JsonSerializer.Serialize(new { service, lines, logs }, JsonPretty);
    }

    private static async Task<string> ToolManageHarnessesAsync(JsonElement args)
    {
        string action = (GetStr(args, "action") ?? "status").Trim().ToLowerInvariant();
        string? harnessId = GetStr(args, "harness_id");

        if (action == "status")
        {
            var mcp = AgentHarnessService.GetHarnessStatuses().Select(s => new
            {
                id = s.Harness.Id,
                name = s.Harness.Name,
                detected = s.IsDetected,
                connected = s.IsConnected,
                config_path = s.Harness.ConfigPath,
                status = s.StatusText
            });
            var models = AgentHarnessService.GetModelHarnessStatuses().Select(s => new
            {
                id = s.Harness.Id,
                name = s.Harness.Name,
                detected = s.IsDetected,
                connected = s.IsConnected,
                config_path = s.Harness.ConfigPath,
                status = s.StatusText
            });
            return JsonSerializer.Serialize(new { mcp_harnesses = mcp, model_harnesses = models }, JsonPretty);
        }

        if (string.IsNullOrWhiteSpace(harnessId))
            throw new ArgumentException("harness_id is required for connect/disconnect actions.");

        if (action == "connect_mcp")
        {
            var (ok, msg) = AgentHarnessService.ConnectHarnessMcp(harnessId);
            return JsonSerializer.Serialize(new { ok, action, harness_id = harnessId, message = msg, note = "Перезапусти харнесс, чтобы он перечитал MCP-конфиг." }, JsonPretty);
        }
        if (action == "disconnect_mcp")
        {
            var (ok, msg) = AgentHarnessService.DisconnectHarnessMcp(harnessId);
            return JsonSerializer.Serialize(new { ok, action, harness_id = harnessId, message = msg }, JsonPretty);
        }
        if (action == "connect_model")
        {
            HubConfig.Reload();
            var hw = await DetectCurrentHardwareAsync();
            string activeFile = ServiceManager.GetActiveLlmFileName();
            int ctx = AgentHarnessService.ComputeRecommendedHarnessContext(hw, activeFile);
            var (ok, msg) = AgentHarnessService.ConnectModelHarness(harnessId, HubConfig.Current.QwenPort, activeFile, ctx);
            return JsonSerializer.Serialize(new { ok, action, harness_id = harnessId, model = activeFile, context_tokens = ctx, message = msg }, JsonPretty);
        }
        if (action == "disconnect_model")
        {
            var (ok, msg) = AgentHarnessService.DisconnectModelHarness(harnessId);
            return JsonSerializer.Serialize(new { ok, action, harness_id = harnessId, message = msg }, JsonPretty);
        }

        throw new ArgumentException("action must be 'status', 'connect_mcp', 'disconnect_mcp', 'connect_model', or 'disconnect_model'.");
    }

    private static string ToolDeleteNote(JsonElement args)
    {
        string fileName = GetStr(args, "file_name") ?? throw new ArgumentException("Provide 'file_name'.");
        string safeName = Path.GetFileName(fileName.Trim());
        if (!string.Equals(safeName, fileName.Trim(), StringComparison.Ordinal))
            throw new UnauthorizedAccessException("file_name must be a plain filename inside the Notes directory.");
        string full = Path.Combine(HubConfig.AssistantNotesDir, safeName);
        bool deleted = AssistantNotesService.DeleteNote(full);
        return JsonSerializer.Serialize(new { ok = deleted, deleted_file = safeName, notes_dir = HubConfig.AssistantNotesDir }, JsonPretty);
    }

    private static string ToolListChatSessions(JsonElement args)
    {
        string? query = GetStr(args, "search_query");
        string? sessionId = GetStr(args, "session_id");
        int limit = Math.Clamp(GetInt(args, "limit") ?? 15, 1, 60);

        var all = ChatSessionService.LoadAll();
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var s = all.FirstOrDefault(x => x.Id.Equals(sessionId.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Чат-сессия не найдена: {sessionId}");
            return JsonSerializer.Serialize(new
            {
                id = s.Id,
                title = s.Title,
                persona = s.PersonaId,
                updated_utc = s.UpdatedAtUtc,
                messages = s.Messages.Select(m => new
                {
                    role = m.Role,
                    content = m.Content,
                    has_image = !string.IsNullOrWhiteSpace(m.ImagePath),
                    timestamp_utc = m.TimestampUtc
                })
            }, JsonPretty);
        }

        var filtered = string.IsNullOrWhiteSpace(query)
            ? all
            : ChatSessionService.FilterSessions(all, query);
        var list = filtered.OrderByDescending(s => s.UpdatedAtUtc).Take(limit).Select(s => new
        {
            id = s.Id,
            title = s.Title,
            persona = s.PersonaId,
            message_count = s.Messages.Count,
            updated_utc = s.UpdatedAtUtc,
            last_preview = s.Messages.LastOrDefault()?.Content is string last
                ? (last.Length > 180 ? last[..180] + "…" : last)
                : ""
        }).ToArray();

        return JsonSerializer.Serialize(new { total = filtered.Count, shown = list.Length, sessions = list }, JsonPretty);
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
