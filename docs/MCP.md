# Brazhnichenko Hub — MCP Server Reference (`v5.6.0`)

`LocalAIHub.Mcp.exe` — локальный **Model Context Protocol (MCP)** сервер (JSON-RPC 2.0 поверх `stdio`, протокол `2024-11-05`), входящий в состав Brazhnichenko Hub. Позволяет внешним AI-агентам и IDE (**Claude Code, Cursor, OpenAI Codex CLI, Windsurf, VS Code Copilot, Antigravity, Claude Desktop**) использовать локальную LLM как бесплатного (`$0`/токен) кодового субагента, безопасно диагностировать железо, устанавливать и запускать локальные движки (`llama.cpp`, `⚡ Strata`, `ComfyUI`), искать в интернете, работать с заметками Obsidian, напоминаниями и пайплайнами Фото/Видео-историй.

---

## Подключение

### Автоматически в 1 клик (Топ-5 Coding Harnesses)
Откройте **Brazhnichenko Hub → Агенты и API** и нажмите **«Подключить MCP»** напротив нужного клиента (или **«Подключить ко всем найденным»**):
- **Claude Code** (`~/.claude.json`)
- **Cursor** (`~/.cursor/mcp.json`)
- **OpenAI Codex CLI** (`~/.codex/config.toml`)
- **Windsurf** (`~/.codeium/windsurf/mcp_config.json`)
- **VS Code Copilot** (`%APPDATA%\Code\User\mcp.json`)
- Плюс **Antigravity** и **Claude Desktop**

Там же можно в 1 клик скопировать или сохранить в корень проекта инструкцию делегирования (`CLAUDE.md` / `AGENTS.md`) и zero-dependency CLI-скрипт `local-subagent.py` для большой модели.

### Вручную (`claude_desktop_config.json` / `mcp.json`)
```json
{
  "mcpServers": {
    "brazhnichenko-hub": {
      "command": "C:\\Users\\<USER>\\AppData\\Local\\LocalAIHub\\app\\LocalAIHub.Mcp.exe",
      "args": []
    }
  }
}
```

---

## Список инструментов (21)

### 0. Кодовый субагент и «Чисто движок» (v5.6.0)

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `delegate_to_local_llm` | Делегирует подзадачу (юнит-тесты, рефакторинг, код-ревью, саммари логов, извлечение фактов, переводы, NDA-данные) локальной LLM в Brazhnichenko Hub (`$0`/токен, офлайн). Сам поднимает движок при `auto_start: true` и отделяет `<think>` от чистого ответа. | `prompt` *(обяз.)*, `task_type` (`tests`/`refactor`/`code_review`/`summarize`/`extract`/`translate`/`draft`/`general`), `context`, `system_prompt`, `model_file`, `temperature`, `max_tokens`, `auto_start` |
| `get_engine_connection_info` | Возвращает живые реквизиты локального API-движка: OpenAI Base URL (`/v1`), Anthropic Messages URL (`/v1/messages`), статус `running`, активную модель, движок (`llama`/`strata`) и список доступных `.gguf`/`.strata`. | — |

### 1. Железо, диагностика и база знаний

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `get_hardware_profile` | Определяет GPU (NVIDIA CUDA / Intel Arc & AMD Vulkan / Apple Silicon Metal), VRAM, RAM, свободное место на диске, совместимость **⚡ Strata Engine**, статус всех движков и голосового стека (`Sherpa-ONNX`, `Whisper`, `Piper`, `FFmpeg`). | — |
| `lookup_gpu_wiki` | Справочник NVIDIA GPU Wiki (GTX 10 → RTX 50) и рекомендации по объёму RAM. | `series` (`10`/`16/20`/`30`/`40`/`50`), `query`, `simulate_ram_gb` |
| `query_hub_knowledge` | Поиск по живой BM25 RAG-базе знаний Хаба (текущее железо, Strata MoE, Поиск 2.0, Vision `mmproj`, диагностика ошибок). | `query` *(обяз.)*, `top_k` (1–8, по умолч. 4) |

### 2. Модели, Hugging Face и локальные движки

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `list_recommended_models` | Каталог моделей (LLM / Vision / ⚡ Strata MoE / Фото / Видео), оценённых под текущий ПК (или симуляцию) с расчётом контекста `CTX ~...` и статусом установки. | `category` (`all`/`text`/`photo`/`video`), `filter` (`all`/`assistant`/`vision`/`strata`), `simulate_gpu`, `simulate_ram_gb` |
| `list_installed_models` | Все установленные модели на диске (`.gguf`, `.strata`, `.safetensors`, LoRA, VAE, апскейлеры). | — |
| `search_huggingface` | Поиск репозиториев на Hugging Face Hub или просмотр списка файлов с размерами и SHA-256 внутри `repo_id`. | `query` или `repo_id`, `limit` |
| `install_model` | Скачивание с докачкой и проверкой SHA-256 либо готового комплекта из каталога (`catalog_id`), либо произвольного файла с Hugging Face. | `catalog_id` или (`repo_id` + `remote_path` + `target_folder`) |
| `install_runtime` | Проверка плана (`dry_run: true`) или установка локального движка в 1 клик. | `runtime` *(обяз.)*: `'llama'`, `'strata'`, `'comfyui'`; `dry_run` |
| `install_voice_module` | Проверка статуса или 1-click установка офлайн-модулей речи. | `module` *(обяз.)*: `'status'`, `'gigaam'`, `'parakeet'`, `'whisper'`, `'piper'` |

### 3. Конфигурация и управление сервисами

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `get_hub_settings` | Текущий `config.json` (API-ключи и токены автоматически маскируются как `"***"`), пути, порты, активная LLM и выбранный движок (`llama` / `strata`), статус HF-токена, голоса и заметок. | — |
| `update_hub_settings` | Изменение настроек LLM, движка и студии: приоритет движка `llm_backend_mode` (`auto`/`strata`/`llama`), контекст, анти-луп (`presence_penalty`, `dry`, `reasoning_budget`), таймер автовыгрузки, STT-модель, параметры Wan 2.2 / SVI, активная модель (`.gguf` или `.strata`). Корневые директории (`llm_root`, `media_root`, `assistant_notes_dir`) защищены от изменения через MCP. | `llm_backend_mode`, `llm_ctx_size`, `llm_idle_unload_minutes`, `active_llm_file`, `desktop_stt_model`, др. |
| `manage_service` | Статус, запуск с автоматическим освобождением конфликтующего GPU-сервиса или остановка `qwen` (llama.cpp / Strata) и `comfyui`. | `action` *(обяз.)*: `'status'`, `'start'`, `'stop'`, `'stop_all'`; `service` (`'qwen'`/`'comfyui'`) |

### 4. Веб-поиск 2.0 и Safe-Tools (Заметки и Напоминания)

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `web_search` | Гибридный **Поиск в интернете 2.0**: Bing Search RSS + Hugging Face READMEs + GitHub Repos + извлечение текста топ-2 страниц (плюс опциональные Tavily / Brave) с контекстной очисткой запроса. | `query` *(обяз.)*, `previous_context` (для follow-up уточнений) |
| `list_notes` | Список и поиск по локальным Obsidian-совместимым `.md` заметкам в песочнице `AssistantNotesDir`. | `search_query`, `tag_filter`, `include_body` |
| `save_note` | Создание новой `.md` заметки с YAML frontmatter строго внутри `AssistantNotesDir`. | `title` *(обяз.)*, `body_markdown` *(обяз.)*, `tags` |
| `manage_reminders` | Просмотр, создание и отмена локальных напоминаний/таймеров Хаба. | `action` *(обяз.)*: `'list'`, `'add'`, `'cancel'`; `text`, `delay_minutes`, `id` |

### 5. ИИ-Режиссёр, Фото- и Видео-истории (ComfyUI)

| Инструмент | Описание | Основные параметры |
|---|---|---|
| `get_director_context` | Читает `media-director-context.md` (установленные модели, правила промптов и режимы `ref_mode`). | — |
| `create_video_story_pipeline` | Сохраняет многоэтапную Видео-историю (`video_story.json`) и при `run_now: true` запускает полный рендер в ComfyUI со склейкой финального MP4. | `stages` *(обяз.)*, `starter_prompt`, `engine`, `width`, `height`, `duration_sec`, `run_now` |
| `create_photo_story_pipeline` | Сохраняет многоэтапную Фото-историю (`photo_story.json`) с привязкой персонажа. | `stages` *(обяз.)* |

---

## Модель безопасности

- Сервер работает **строго локально через `stdio`** — никаких открытых сетевых портов без ведома пользователя.
- API-ключи (`WebSearchTavilyKey`, `WebSearchBraveKey`) и `UpdateServerToken` шифруются на диске через **Windows DPAPI** и **никогда не возвращаются** в ответах `get_hub_settings` / `update_hub_settings` (маскируются как `"***"`).
- Корневые пути (`llm_root`, `media_root`, `assistant_notes_dir`) **заблокированы для изменения через MCP** — сменить их можно только вручную в UI Хаба.
- Запись заметок (`save_note`, `list_notes`) жёстко ограничена песочницей `AssistantNotesDir` (`IsPathInsideNotesDir`, только `.md`).
- Отсутствуют инструменты произвольного выполнения shell-команд или чтения/записи системных файлов.
