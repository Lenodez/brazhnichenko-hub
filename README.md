<div align="center">
  <img src="docs/screenshots/app-icon.png" width="84" height="84" alt="Brazhnichenko Hub Icon" />
  <h1>Brazhnichenko Hub v5.17</h1>
  <p><strong>Автономный локальный AI-хаб в дизайне Industrial Mono — Android NPU · Windows (CUDA / Vulkan / ⚡ Strata) · macOS · Linux</strong></p>
  <p>
    <a href="https://github.com/Lenodez/brazhnichenko-hub/releases/latest"><img src="https://img.shields.io/github/v/release/Lenodez/brazhnichenko-hub?style=flat-square&color=FF521B&label=Release" alt="Latest Release" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-34D399?style=flat-square" alt="License: MIT" /></a>
    <a href="docs/MCP.md"><img src="https://img.shields.io/badge/MCP-34%20Tools-FF521B?style=flat-square" alt="MCP 34 Tools" /></a>
    <a href="https://github.com/Lenodez/brazhnichenko-hub/releases/latest"><img src="https://img.shields.io/badge/Android-Snapdragon%20NPU%20%2F%20GPU-18181D?style=flat-square" alt="Android ARM64" /></a>
    <a href="https://github.com/Lenodez/brazhnichenko-hub/releases/latest"><img src="https://img.shields.io/badge/Desktop-Windows%20%C2%B7%20macOS%20%C2%B7%20Linux-18181D?style=flat-square" alt="Desktop Platforms" /></a>
  </p>
</div>

Приватный локальный AI-хаб для запуска открытых **GGUF и `.strata` LLM, Vision-моделей, быстрой офлайн-диктовки (Sherpa-ONNX GigaAM v2 / Parakeet v3) и генерации медиа (ComfyUI)** полностью на вашем устройстве — на смартфоне (**Qualcomm Snapdragon Hexagon NPU + Adreno GPU + ARM64 CPU**) и на компьютере (**Windows WPF .NET 11 с NVIDIA CUDA / Intel Arc & AMD Vulkan / ⚡ Strata Engine, macOS Apple Silicon Metal, Linux x64/ARM64**). Без облачных подписок, телеметрии и утечки данных.

---

## Что нового в `v5.17` (Полный MCP 34 инструмента: Конвейер, Фото/Видео/Vision, Голос STT/TTS, Логи и Харнессы)

- **+11 новых MCP-инструментов и 3 крупных апгрейда (итого 34 инструмента в `LocalAIHub.Mcp`, `v5.17.0`):**
  - **Управление Конвейером задач (`manage_pipeline_task`):** утверждение `WAIT_APPROVAL`, возобновление `FAILED`/`NEEDS_HUMAN`/`STOPPED` (`approve_or_resume`), остановка (`stop`), удаление (`remove`) и очистка завершённых (`clear_finished`).
  - **Генерация медиа, Vision и Галерея:** прямая генерация одиночного фото (`generate_photo`) и видео (`generate_video`), опция `run_now=true` в `create_photo_story_pipeline`, поддержка `image_path` / `image_paths` (Vision) прямо в `delegate_to_local_llm` и песочница Галереи (`manage_gallery`: `list` / `inspect` / `delete` только внутри папок вывода Хаба).
  - **Офлайн-голос STT и TTS:** распознавание аудиофайлов (`transcribe_audio` через Sherpa-ONNX GigaAM v2 RU / Parakeet v3 или whisper.cpp) и синтез речи в WAV (`synthesize_speech` через Piper HD / системный TTS).
  - **Полное управление Strata, моделями, логами, харнессами, заметками и чатами:** в `update_hub_settings` добавлены `strata_effort`, `strata_anti_loop` и `strata_qwen4_loop`; добавлены безопасное удаление моделей (`delete_model` с `dry_run` и `confirm=true`, сохраняющее общие файлы PLE/Vision/VAE), чтение логов движков (`get_service_logs`), 1-клик управление MCP и локальными харнессами (`manage_harnesses`), удаление заметок (`delete_note`) и чтение/поиск истории чатов (`list_chat_sessions`).
  - **Песочница безопасности сохранена:** корневые пути, токены/API-ключи и самообновление приложения по-прежнему закрыты для MCP.

### Ранее в `v5.16` (Поддержка Microsoft FreeHand: MCP + Локальные модели ⚡ Strata + WSL2)

- **1-клик MCP-коннекторы в macOS / Linux версии Хаба (`v5.16.1`):** в веб-интерфейсе CrossPlatform («Система → MCP-сервер») добавлены 1-клик кнопки подключения/отключения 23 MCP-инструментов и копирования CLI-команды для **Claude Code (`claude` CLI → `~/.claude.json`)**, Cursor, OpenAI Codex CLI, Windsurf, VS Code, Antigravity, Claude Desktop и Microsoft FreeHand (ранее 1-клик кнопки были только в Windows WPF).
- **1-клик поддержка [`microsoft/FreeHand`](https://github.com/microsoft/FreeHand) в «Агенты и API» (`v5.16.0`):**
  - **MCP-коннектор (`~/.freehand/config.json` → `mcp_servers`)**: подключает все 23 MCP-инструмента Brazhnichenko Hub (включая `enqueue_pipeline_task` и `delegate_to_local_llm`) с автоматической синхронизацией WSL2 на Windows (конвертация пути в `/mnt/<drive>/.../LocalAIHub.Mcp.exe`, проверено вживую: `freehand mcp tools brazhnichenko-hub` видит все 23 инструмента!).
  - **1-клик коннектор локальных моделей (`provider: "openai-chat"`, `auth: "none"`, `reasoning_effort: "low"`, именованное подключение `connections["brazhnichenko-hub"]`)**: безопасно сохраняет существующие `mcp_servers`, `trusted_dirs` и другие подключения + добавлена кнопка сниппета **FreeHand (Microsoft)** и гайд под macOS / Linux / Windows WSL2.
  - **Эмпирический тест на новой задаче `LogPulse` (потоковый парсер логов + p50/p95/p99 + аномалии + CLI + `.log.gz`, 9-балльный black-box грейдер):** `FreeHand + Qwen 4 Balanced` (`v5.15.6` чемпион) набрал **9/9** (39 юнит-тестов, **0 ошибок инструментов** из 19 вызовов `bash`, **`97.9%` KV reuse**, `57.3 tok/s`, **384 сек** — на 37% быстрее и в 2.3× экономнее по токенам, чем `FreeHand + Compact`!), подтверждая вывод статьи Microsoft, что минималистичный FreeHand раскрывается на более сильных моделях, тогда как `pi + Compact` остаётся самым быстрым по чистому времени (`170 сек`, `166.9 tok/s`, 9/9).

### Ранее в `v5.15` (Гибридный Конвейер в 1 клик: Большая модель → Локальный код + Автозапуск из MCP)

- **Адаптивные таймауты (`480s`) и защита от ложного `NEEDS_HUMAN` при таймауте Stage 4 Review (`v5.15.7`):** дефолтный таймаут шагов Конвейера увеличен с `240s` до **`480s`** (`ResolveEffectiveStepTimeoutSec` автоматически поднимает таймаут до `480s` и для старых задач на `Balanced` / `Ultra` / GGUF, чтобы крупные шаги не обрывались на 4-й минуте). На повторном ревью (`review#cycle2`) ревьюер теперь получает предыдущий `.pipeline/REVIEW.md` с инструкцией проверить именно внесённые правки без полного переаудита с нуля, а при таймауте без явного `STATUS:` Хаб больше не затирает `REVIEW.md` заготовкой и не роняет задачу в `NEEDS_HUMAN` — вместо этого делает сфокусированный повтор или ставит воспроизводимый `FAILED` для 1-клик «Продолжить».
- **Оптимизация пресета `Qwen 4 35B-A3B — Balanced` (и `Ultra`) для 12–16 ГБ VRAM в ⚡ Strata (`v5.15.6`):** эмпирически на RTX 4080 16 ГБ (17 прогонов, 3 фазы + полный E2E-тест `pi`) обнаружено, что при частичном оффлоаде экспертов `Balanced` в RAM (50%/50%) включённый MTP-драфтер отбирает `766 МБ` VRAM, режет `prefill chunk 512 → 256`, вызывает WDDM-пейджинг и умножает пересылку RAM-экспертов по PCIe (`38–41 tok/s` decode, `210–355 tok/s` prefill). Добавлен автоматический hardware-aware тюнинг `ResolveStrataOffloadTuning`: для `Balanced` на `< 22 ГБ` VRAM (и `Ultra` на `< 30 ГБ`) автоматически отключается MTP, задаётся оптимальный `--vram-reserve 1024`, сохраняется `--kv int8`, в режиме «Авто» выбирается контекст `64K` (при явном выборе `128K` используется `128K`), а `★ Medium · 3K` использует нативный `effort=low + 3072` для всех `.strata`-тиров Qwen 4 — ускоряя `Balanced` на 16 ГБ до **`52–58 tok/s` decode (+41%) и `767–853 tok/s` prefill (×2.4)** при `0` зацикливаний и `52.4%` горячих экспертов в VRAM! На картах `24+ ГБ` (`Balanced`) и на `Compact` (100% экспертов в VRAM) быстрый MTP (`160 tok/s`) сохраняется без изменений.
- **Исправлена работа 2-й и последующих фич в одном репозитории (`v5.15.5`):** при старте новой задачи в репозитории, где в `main/.pipeline/` остались старые `SPEC.md` / `TASKS.md` (все `[x]`) / `PROGRESS.md` / `REVIEW.md` от предыдущей смерженной фичи, Хаб теперь однократно очищает старые артефакты и перезаписывает новые `SPEC.md` и `TASKS.md` (`WorkspacePrepared`), не затирая прогресс при последующих `resume`.
- **Устранён бесконечный QA-цикл «NaN whack-a-mole» (`v5.15.4`):** после починки `FIX-QA` / `FIX-REVIEW` и зелёного прогона всех тестов конвейер сразу переходит в Stage 4 (Review), не заставляя QA придумывать новые синтетические ломалки; промпт Stage 3 QA сфокусирован строго на контрактах `SPEC.md` с явным запретом искусственной порчи приватных полей через `NaN`/`Infinity`.
- **Устранён лимит Windows 32 КБ на длину промпта в Stage 3 QA / Stage 4 Review (`v5.15.3`):** `RalphPipelineService` теперь передаёт промпты в `pi -p` через UTF-8 `stdin` вместо аргументов командной строки `CreateProcess`, полностью снимая ошибку *«Имя файла или его расширение имеет слишком большую длину»* на больших `git diff`. Также восстановлена автоматическая подгрузка истории шагов в «Живой лог» после перезапуска Хаба.
- **Напоминание о перезапуске харнесса после подключения MCP (`v5.15.2`):** добавлено в уведомления после нажатия «Подключить MCP», в карточке MCP-коннекторов («Агенты и API») и в гибридном режиме «Конвейера».
- **Исправлен путь MCP для Antigravity 2.0 (`v5.15.1`):** коннектор Antigravity теперь записывает `brazhnichenko-hub` в актуальный глобальный конфиг **`~/.gemini/config/mcp_config.json`** (Antigravity 2.0) с синхронизацией legacy `~/.gemini/antigravity/mcp_config.json`, чтобы все 23 MCP-инструмента сразу появлялись в новых чатах Antigravity.
- **Переработан гибридный режим в «Конвейере» (`v5.15.0`):** вместо пустых полей папок теперь открывается одна понятная карточка **«Шаг 1. Скопируй стартовый промпт в чат большой модели (Antigravity / Claude Code / Cursor / Codex)»** — большая модель сама проверяет связь по MCP (`get_engine_connection_info` + `get_pipeline_status`), подтверждает готовность и спрашивает, что вы хотите сделать.
- **Автозапуск очереди из MCP:** когда большая модель отправляет утверждённый `SPEC.md` + `TASKS.md` через `enqueue_pipeline_task`, Хаб автоматически замечает новую задачу и сам запускает локальный 4-стадийный конвейер (Stage 2→3→4 за `$0`). Ручной импорт `SPEC/TASKS` из папки для веб-чатов без MCP аккуратно спрятан в сворачиваемый блок. Чек-лист готовности автоматически сворачивается, когда всё настроено (`3/3`).

### Ранее в `v5.14` (Встроенный 4-стадийный Конвейер задач Ralph + MCP-очередь)

- **Критичный хотфикс запуска `v5.14.5`:** устранена блокировка UI-потока WPF (`SynchronizationContext` deadlock) при старте окна из-за `RunProcessAsync(...).GetAwaiter().GetResult()` в проверке `git --version` / автоинициализации Git; переведено на потокобезопасный `RunProcessSync` + `ConfigureAwait(false)` и закрыто регрессионным тестом.
- **Мини-гайд «Быстрый старт» с живым чек-листом окружения и подсказкой `?` для гибридного режима (`v5.14.4`):** вверху раздела «Конвейер» появилась сворачиваемая панель с проверкой `Git`, `pi CLI`, выбранной модели/effort и подключённых MCP-харнессов, быстрыми кнопками перехода (`Выбрать модель / Effort ↗`, `Подключить MCP ↗`) и подсказкой `?` для гибридного режима с копированием готовых промптов для ChatGPT/Claude и MCP-агентов.
- **Подсказка `?` и шаблон ТЗ в Конвейере (`v5.14.3`):** возле поля описания задачи появилась кнопка `?` с 5 правилами написания чёткого ТЗ для локальной модели и кнопкой «Вставить шаблон ТЗ» в 1 клик.
- **Шаблон `C# / .NET (xUnit)` для автосоздания проектов (`v5.14.2`):** в выпадашке «Шаблон (если пусто)» и в MCP `init_template: "dotnet"` добавлена генерация готового .NET-решения (`*.sln`, `src/<Name>`, `tests/<Name>.Tests` с xUnit + автоподбором установленного `.NET SDK` и `AGENTS.md`), сразу проходящего `dotnet test`.
- **Автосоздание папки, Git-репозитория и стартового шаблона (`v5.14.1`):** больше не нужно вручную делать `git init` и стартовый коммит — достаточно ввести любой путь (даже новый, например `D:\doodle-game`) в поле рабочей папки, выбрать шаблон (`Авто / JS+Node / C# .NET / Python / Только Git`), и Хаб сам создаст папку, проинициализирует Git, добавит базовые файлы (`package.json`, `AGENTS.md`, `smoke.test.js` для пустых папок — не трогая существующие проекты) и сразу запустит `git worktree` (работает и через UI, и через MCP `enqueue_pipeline_task`).
- **Новый раздел «Конвейер» в сайдбаре + нативный C# движок `RalphPipelineService` (`v5.14.0`):** однопоточный Spec-Driven конвейер для 1 GPU поверх `pi -p --no-session --tools ...` и локального ⚡ Strata:
  - **4 изолированные стадии:** `1. PM (SPEC.md + TASKS.md)` → `2. Dev TDD (FIFO + внешний тест-гейт + PROGRESS.md)` → `3. QA (git-gate только tests/ + авто-возврат FIX-QA)` → `4. Independent Reviewer (строго read-only --tools read → REVIEW.md)`.
  - **2 режима запуска:** полный локальный цикл с паузой `WAIT_APPROVAL` (проверить `SPEC.md`/`TASKS.md` и нажать «Утвердить») + **гибридный режим (Stage 2→4)** из готовых `SPEC.md`/`TASKS.md`, изоляция через `git worktree`, автоподъём Strata Compact, лимит циклов QA/Review и живой лог + телеметрия (`tok/s`, `KV reuse %`, `MTP %`).
  - **Новые MCP-инструменты (всего 23):** `enqueue_pipeline_task` (облачный агент может передать inline `spec_markdown` + `tasks_markdown` прямо в FIFO-очередь Хаба на локальное выполнение за `$0`) и `get_pipeline_status`.

### Ранее в `v5.13` (Проверенный пресет ⚡ Strata Qwen 4 Compact + `pi` compat)

- **Выделенный зелёный пресет `★ Medium · 3K [РЕКОМЕНДУЕТСЯ]` с автонастройкой (`v5.13.1`):** в списке `EFFORT (STRATA)` рекомендуемый пресет выделен зелёным цветом и бейджем `РЕКОМЕНДУЕТСЯ`; при его выборе автоматически включается `Анти-луп (fp16 KV · 1 слот · recover)`, отключается `Loop 2x` (оставляя быстрый MTP) и синхронизируются подключённые харнессы (`pi` / OpenCode).
- **Проверенный пресет для `Qwen4-35B-A3B-Compact.strata` (`v5.13.0`):** по результатам 6-конфигурационного бенчмарка в многоходовом кодинге (`pi` CLI, 35 запросов, 36K токенов) Хаб теперь автоматически включает для Qwen 4 Compact оптимальный профиль без петель и таймаутов:
  - **1 слот (`parallel: 1`) + точный `--kv fp16`** на картах `≥ 15 ГБ` (RTX 4080 16 ГБ: `14.6 / 16.4 ГБ` при 128K + MTP) — повышает **KV reuse до 62–99%** и ускоряет работу на ~30% (160–176 tok/s, MTP accept 72.6%) по сравнению с `int8` и авто-3 слотами;
  - **Нативный `effort=low` + бюджет 3072 токенов** для пресета `Medium` на Compact (включая запись обоих ключей `effort` и `reasoning_effort` + `reasoning_close_retry: true`), полностью убирающий `Hmm. Hmm.`-перепроверки и 180-секундные зависания (6.2× быстрее базового `high`);
  - **Официальный `compat` для `pi` (`~/.pi/agent/models.json`):** добавлены `supportsDeveloperRole: false` и `supportsReasoningEffort: false`, чтобы `pi` не отправлял роль `developer` и не перезаписывал серверный `effort` на `medium/high`.

### Ранее в `v5.12` (Анти-луп, Live-телеметрия и `llama.cpp` n_ctx)

- **Исправлен контекст и телеметрия `llama.cpp` для `pi` / OpenCode (`v5.12.3`):** `InferenceTelemetryService` больше не путает `llamacpp:n_tokens_max` (длина последнего запроса) с реальным окном контекста `n_ctx` — читает истинный `n_ctx` из `GET /props` (устраняет обрезку `contextWindow` до 9K–12K в `pi` и ошибку `Response was truncated before completion`). Также добавлен расчёт средних `decode tok/s`, `prefill tok/s` и `KV-кэш reuse %` из кумулятивных счётчиков `llama-server`, когда gauge-метрики в простое равны 0.
- **Официальный сэмплинг Qwen 4 + серверный `reasoning_loop_recovery: "recover"` (`v5.12.2`):** убраны `repetition_penalty > 1.0` и `presence_penalty` в Thinking-режиме (которые вызывали синонимичный «слоп» на Qwen 4). Анти-луп теперь использует только фразовый детектор петель Strata (`reasoning_loop_recovery: "recover"`), бюджет `<think>` и официальный сэмплинг Qwen 4 / Unsloth (`temp 1.0 / top_p 0.95 / top_k 20` для Thinking; `temp 0.7 / top_p 0.80 / presence_penalty 1.5` для Non-thinking `Off`).
- **Настоящий серверный анти-луп Strata (`v5.12.1`):** при включённом чекбоксе «Анти-луп» и наличии подготовленного launch-конфига Хаб запускает `serve.server` напрямую с пропатченным `strata-active-launch.json`, гарантированно активируя на стороне сервера встроенный **`reasoning_loop_recovery: "recover"`** (сам прерывает петли `Hmm. Hmm.` в `<think>` и переводит в ответ), **`presence_penalty: 0.8`**, **`repetition_penalty: 1.08`**, **`penalty_last_n: 256`** и жёсткий потолок **`temperature <= 0.7`** для всех клиентов (включая OpenCode) с сохранением MTP.
- **Анти-луп, выбор `Effort` (`Medium` по умолчанию) и `Loop 2x` для ⚡ Strata Qwen 4 (`v5.12.0`):**
  - В карточке **«Агенты и API → Чисто движок»** добавлены переключатель **`EFFORT (STRATA)`** (`Medium` = `--effort high` + лимит 3072 токенов `<think>`, `Low` = 1.5K, `Off`, `High` = 6K, `X-High`), чекбокс **«Анти-луп (penalty + лимит `<think>`)»** (вкл по умолчанию) и опциональный **`Loop 2x (Qwen 4 · 147 МБ)`** с автодокачкой `Qwen4-35B-A3B-Loop.safetensors`.
  - Автоматически записывает официальный `run-defaults.json` Strata (`reasoning_budget_tokens` + `sampling`: `temperature 0.7`, `top_p 0.95`, `top_k 20`) и прокидывает в `opencode.json` анти-луп опции (`presencePenalty: 0.6`, `frequencyPenalty: 0.1`, `temperature: 0.7`) без отключения MTP-драфтера — убирает петли `Hmm. Hmm. OK.` на `Qwen 4 Compact` в кодовых агентах.
- **Исправлена кодировка UTF-8 в логах и статус-строке Strata / `llama.cpp` (`v5.11.4`):** добавлены `StandardOutputEncoding = Encoding.UTF8` и `StandardErrorEncoding = Encoding.UTF8` при перехвате вывода процессов (убирает кракозябры вроде `вЂ¦` вместо `…` в строке состояния Windows).
- **Выбор контекста до 1M и автосинхронизация с OpenCode / `pi` (`v5.11.3`):** в карточке **«Агенты и API → Чисто движок»** добавлен выпадающий список **`КОНТЕКСТ (KV · OPENCODE)`** (`Авто`, `32K`, `64K`, `128K`, `256K`, `512K`, `1M`) с оценкой объёма KV-кэша. При запуске движка или смене контекста реальный `max_context` (до **1M** для Strata Qwen 4 с эластичным `kvgrow`) автоматически записывается в подключённые харнессы (`OpenCode`, `pi`, `Continue`, `Aider`, `Goose`), а `output` повышен до `32768` на контекстах `≥ 128K`.
- **Автоподбор `--ple q4 / q8` для Qwen 4 Strata (`v5.11.2`):** при запуске `Qwen4-35B-A3B-Compact.strata` на ПК с 32+ ГБ ОЗУ Strata по умолчанию пыталась искать `PLE-Q8_0.gguf` (21.8 ГБ) вместо скачанного `PLE-Q4.gguf`. Теперь Хаб автоматически передаёт `--ple q4` (или `--ple q8`) в зависимости от того, какая PLE-таблица реально лежит на диске.
- **Опциональное открытие WebUI в браузере в режиме «Чисто движок» (`v5.11.1`):** запуск модели из «Агенты и API → Чисто движок», сворачивание в трей и `--engine-only` больше не открывают встроенный браузерный интерфейс движка автоматически. Добавлена галочка «Открывать WebUI в браузере при запуске» (выкл по умолчанию) и кнопка **`WebUI ↗`** для ручного открытия.
- **Live-телеметрия скорости инференса для любых клиентов (`v5.11.0`, Windows + macOS + Linux):**
  - В верхнюю rack-mount панель телеметрии добавлен 4-й модуль **`LLM SPEED`** со спарклайном `tok/s` в реальном времени, а во вкладке **«Агенты и API → Чисто движок + OpenCode / pi / Aider»** — карточка **«Live-телеметрия инференса»** с `Decode tok/s`, `Prefill tok/s`, `KV-кэш reuse %`, `MTP / Draft accept %`, счётчиком сессии и списком последних 5 запросов.
  - Работает напрямую через `GET /metrics` запущенного движка (**⚡ Strata** JSON и **`llama.cpp`** Prometheus) с **0% оверхеда на инференс** — показывает реальную скорость вне зависимости от того, какой клиент шлёт запросы (**OpenCode**, **`pi`**, **Aider**, **Claude Code**, **Continue**, **Goose**, встроенный чат, `Alt+Space` или MCP).
  - Интегрирована с автовыгрузкой по простою (внешняя активность OpenCode / агентов не даёт выгрузить модель) и продублирована в CrossPlatform Web UI (`GET /api/llm/telemetry`).
- **Автодокачка токенизатора Qwen 4 для ⚡ Strata (`v5.10.2`):** при запуске `.strata`-моделей Qwen 4 через `--model-path` Strata работает в режиме `own=True` и ищет 4 файла Hugging Face токенизатора (~13.3 МБ) локально в `models/tokenizer/`. Теперь они включены в каталог всех 3 паков Qwen 4 Strata и автоматически докачиваются перед стартом движка (с очисткой недостроенного `launch/*.json`, если `vocab.json` отсутствовал).
- **Проверка версии ⚡ Strata Engine и автоочистка кэша Qwen 4 (`v5.10.1`):** перед запуском `.strata`-моделей Qwen 4 проверяется наличие модуля `qwen4_family.py` и минимальная версия `strata-control ≥ 0.1.75.0` (Strata v0.2.26+). При устаревшей Strata вместо загадочной ошибки `код 6 / missing key intermediate_size` показывается понятная подсказка обновить движок в 1 клик, а устаревший кэш `sq-20-32k.json` и папки `inkling-2-mini-custom-qwen4-*` автоматически очищаются перед стартом. Вкладка **«Система → Конфигурация»** теперь отображает точную версию Strata и статус совместимости с Qwen 4; кнопка подрежима переименована в **«Чисто движок + OpenCode / pi / Aider»**.
- **1-клик подключение запущенной модели к опенсорсным кодовым харнессам (`v5.10.0`, closes #2):** во вкладке **«Агенты и API → Чисто движок + OpenCode / pi / Aider»** добавлены карточки прямого подключения локальной модели в **`pi`** (`~/.pi/agent/models.json`), **`OpenCode`** (`~/.config/opencode/opencode.json`), **`Aider`** (`~/.aider.conf.yml`), **`Continue`** (`~/.continue/config.yaml`) и **`Goose`** (`~/.config/goose/config.yaml`) без затирания существующих облачных провайдеров. После подключения показывается готовая команда запуска, пошаговая инструкция и персональные рекомендации по контексту и KV-кэшу под ваш ПК с кнопкой **«Применить контекст»** в 1 клик.
- **Точный расчёт контекста и SSD-подпись для Qwen 4 / Nemotron-3 (`v5.10.0`):** `HardwareAdvisor` учитывает сверхмалый KV-кэш гибридной архитектуры GatedDeltaNet + QSA (`~0.012 ГБ / 1K`, добавлена ступень **`CTX ~256K`**) и честно отображает рабочий набор RAM/VRAM отдельно от PLE-таблицы на SSD.
- **Qwen 4 35B-A3B MoE + Vision + 1M контекст в 1 клик (`v5.9.0`, Windows + macOS + Linux):**
  - Добавлены **3 нативных пака ⚡ Strata** (`Compact`, `Balanced`, `Ultra` из `strata-engine/Qwen4-35B-A3B-Strata` с таблицей `PLE-Q4` на SSD, `MTP` и `Vision`, совместимы со Strata v0.2.26+).
  - Добавлены **3 динамических GGUF-пака `llama.cpp` / Vulkan** (`UD-IQ2_XXS`, `UD-IQ3_XXS`, `UD-IQ4_XS` из `unsloth/Qwen4-35B-A3B-GGUF` с `mmproj-F16.gguf`) — запускаются в том числе на ноутбуках с **Intel Arc 140V (16 ГБ)** через Vulkan.
  - Автоматический флаг `--lazy-mode auto` для `llama-server` на моделях Qwen 4 (чтобы ~10.7 ГБ таблица n-gram эмбеддингов PLE оставалась на SSD без OOM), скрытие служебных файлов (`-PLE-`, `-MTP.strata`, `mtp-*.gguf`) из списка моделей и строгий подбор `mmproj` без пересечения поколений Qwen 3.6 / Qwen 4.
- **Проверка авторизации Hugging Face в MCP `install_model` (`v5.9.0`):** перед скачиванием моделей через MCP проверяется наличие и валидность токена `hf_...`; без входа возвращается `auth_required: true` с инструкцией подключения (плюс троттлинг прогресса в `stderr`).
- **Контекстный скилл просмотра экрана `<see_screen/>` (`v5.8.0`, Windows `Alt+Space` + Android системный ассистент):** модель теперь сама понимает по контексту, нужно ли ей смотреть на экран. Обычные вопросы и веб-поиск идут **текстом без тяжёлого кодирования картинки**, а если вопрос касается экрана (*«что здесь написано»*, *«помоги с ошибкой»*, *«переведи окно»*), модель сама вызывает `<see_screen/>` и получает заранее снятый скриншот (можно даже сцеплять `<see_screen/>` → `<web_search>`!).
- **Подключение Hugging Face в первом запуске + исправленное поле токена (`v5.8.0`, Windows + macOS/Linux + Android):**
  - В мастере первого запуска на Windows (`FirstStartChecklistWindow`) и в шапке Каталога на **macOS/Linux** и **Android** добавлен шаг **«Вход в Hugging Face для максимальной скорости загрузки»** с полноценным полем `hf_...` и кнопкой «Подключить».
  - В Настройках Windows (`SystemTabView`) исправлено схлопывание поля ввода HF-токена в маленький квадратик (переведено на 2-колоночный `Grid` с `MinWidth="260"` и плейсхолдером `hf_...`).
- **Агентский скилл `web_search` раскатан на ВСЕ платформы (`v5.7–v5.8`, Windows + macOS/Linux + Android):** убран слепой пред-поиск на всех клиентах — модель сама решает, нужен ли выход в интернет, и сама формулирует чистый поисковый запрос.
- **RFC 8305 Happy Eyeballs IPv4/IPv6 (`v5.7.0`, fixes #1):** устраняет 15-секундный таймаут авторизации и скачивания с Hugging Face при нерабочем IPv6 на VPN без `DOTNET_SYSTEM_NET_DISABLEIPV6=1`.
- **Сценарий 1 — Локальный кодовый субагент для большой модели (`v5.6.0`):**
  - Новая вкладка **«Агенты и API»** с подключением MCP в **1 клик** в **Топ-5 кодовых харнессов** — **Claude Code** (`~/.claude.json`), **Cursor** (`~/.cursor/mcp.json`), **OpenAI Codex CLI** (`~/.codex/config.toml`), **Windsurf** (`~/.codeium/windsurf/mcp_config.json`) и **VS Code Copilot** (`Code/User/mcp.json`), плюс **Antigravity** и **Claude Desktop** (безопасный merge без затирания существующих серверов + кнопка «Подключить ко всем найденным»).
  - Новые MCP-инструменты **`delegate_to_local_llm`** и **`get_engine_connection_info`** (всего **21 инструмент**): большая облачная модель (Claude Opus / GPT-5 / Gemini Pro) делегирует рутинные тесты, рефакторинг, саммари логов, код-ревью и NDA-тексты локальной модели (`$0`/токен, автостарт движка, отделение `<think>`).
  - Готовые к копированию и сохранению в проект **протокол делегирования (`CLAUDE.md` / `AGENTS.md`)** и zero-dependency Python CLI-скрипт **`local-subagent.py`**.
- **Сценарий 2 — «Чисто движок» (`v5.6.0`):**
  - Минималистичная панель запуска локальной модели (`.gguf` / `.strata` + `Авто` / `⚡ Strata` / `llama.cpp`) как чистого **OpenAI (`/v1`) и Anthropic (`/v1/messages`) API-сервера** для подключения любого внешнего харнесса.
  - Готовые сниппеты подключения (**OpenAI API**, **Claude Code `ANTHROPIC_BASE_URL`**, **OpenAI Codex CLI**, **OpenCode / Cline / Roo Code / Aider**), кнопка **«Свернуть движок в трей»** и CLI-флаг **`LocalAIHub.exe --engine-only`** для прямого старта движка в системный трей.
- **4 темы интерфейса с мгновенным переключением в 1 клик (`v5.5.0`):** **Industrial Mono**, **Warm Editorial Craft**, **Daylight Paper & Ink** (светлая) и **Cinema Slate** — переключаются без перезапуска (`Ctrl+Shift+T`) на Windows, macOS, Linux и Android.
- **Стабильность Android 15+, паритет CrossPlatform, Windows Job Objects и CI (`v5.5.0`):** `onTimeout()` + `bindService(BIND_IMPORTANT)` + `opencl` + строгий `--mmproj` на Android, **⚡ Strata** и **Поиск 2.0** на macOS/Linux, `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, оптимизация UI и GitHub Actions CI.

- **⚡ Второй LLM-движок Strata MoE Engine (`v5.4.0`, MIT):** встроенная поддержка [`Niko1221/Strata`](https://github.com/Niko1221/Strata) с адаптивным кэшем экспертов в VRAM, одновременным расчётом CPU+GPU, SSD-оффлоадом n-gram таблиц и спекулятивным декодингом **DFlash 2 / MTP**. Устанавливается в 1 клик (`~68 МБ`, SHA-256) для NVIDIA CUDA 12/13, AMD HIP, Apple Silicon Metal и Linux Intel SYCL. В каталоге доступны **Inkling 2 Mini (SQ-10 / SQ-15 / GSQ-RCO IQ3_S)**, **Qwen 3.8 Flash Next Coder** и **Qwen 3.6 35B-A3B MoE** + нативный **Anthropic API (`/v1/messages`)**.
- **Поиск в интернете 2.0 (`v5.4.1`):** полностью обновлённый бесплатный гибридный веб-поиск без API-ключей (**Bing Search RSS** + параллельный **Hugging Face API** с чтением таблиц бенчмарков и архитектуры из `README.md` + **GitHub API** + извлечение текста топ-2 веб-страниц + опциональные Tavily / Brave). Умеет очищать разговорный шум, склеивать уточнения (*«Это MoE модель, поищи получше»*) с контекстом предыдущего вопроса и показывает раскрывающийся блок **`ИСТОЧНИКИ`** с кликабельными ссылками прямо в Чате 2.0.
- **Персональный ассистент ПК (`Alt+Space`, Safe-Tools + мгновенный прогрев `v5.4.4`):** поверх любых окон, строго в безопасной песочнице — сразу начинает фоновый прогрев LLM в память при нажатии `Alt+Space` (пока вы диктуете, печатаете или идёт веб-поиск параллельно с загрузкой весов), создаёт **Obsidian-совместимые `.md` заметки** с YAML frontmatter и встроенным редактором (`Ctrl+S`, теги), ставит **локальные напоминания/таймеры** с уведомлением Windows, анализирует экран через Vision и использует детерминированный классификатор намерений.
- **Усиление безопасности (`v5.4.4`, Security Hardening):** шифрование API-ключей и токенов через Windows DPAPI (`dpapi:`), маскирование секретов и блокировка выхода из песочницы в MCP, авторизация по криптографическому токену `X-Hub-Auth` + проверка `Host`/`Origin` + CSP + защита от Port Squatting и DOM XSS на локальных HTTP-серверах (macOS/Linux и Android), защита от Zip-Slip / Path Traversal / SSRF и строгий HTTPS + обязательная проверка SHA-256 при автообновлении.
- **Быстрый офлайн-голос Sherpa-ONNX на Windows (`v5.3.0`):** те же модели, что на Android — **GigaAM v2 Russian (~230 МБ, ~14× быстрее реального времени на CPU)** и **NVIDIA Parakeet-TDT v3 (~670 МБ, RU+EN)** — с живым индикатором громкости микрофона и авто-остановкой по тишине (`~1.25 с`).
- **Нативная поддержка Windows Intel Arc / AMD Vulkan (`v5.2.0–v5.2.3`):** авто-определение встроенной/дискретной графики (включая **Intel Arc 140V 16–18 ГБ**), 8 проверенных **Vision-комплектов** (`Qwen 3 VL 4B/8B/30B`, `Gemma 3 4B/12B/27B`, `Qwen 2.5 VL 3B/7B`), калькулятор рекомендуемого контекста (`CTX ~...`), «★ Топ популярных на HF под мой ПК», фильтры «Для ассистента» / «Только Vision» / «⚡ Strata MoE», чек-лист первого запуска и плавный скролл тачпадом.
- **MCP-сервер v5.6 (21 инструмент):** `LocalAIHub.Mcp.exe` с `delegate_to_local_llm` и `get_engine_connection_info` для Claude Code, Cursor, Codex CLI, Windsurf, VS Code Copilot, Antigravity и Claude Desktop — подробности в [**docs/MCP.md**](docs/MCP.md).

---

## Скачать готовые сборки (`v5.10.0`)

Перейдите в [**Releases → Latest (`v5.10.0`)**](https://github.com/Lenodez/brazhnichenko-hub/releases/latest) и выберите пакет под свою платформу:

| Платформа | Артефакт в Releases | Описание |
|---|---|---|
| **Windows (x64)** | `BrazhnichenkoHub-Setup.exe` | Нативное WPF-приложение (.NET 11) + инсталлятор: 4 темы, вкладка **«Агенты и API»** (1-click MCP в Топ-5 харнессов + «Чисто движок» `--engine-only`), `llama.cpp` + **⚡ Strata Engine**, Чат 2.0, `Alt+Space` ассистент, Sherpa-ONNX STT, ComfyUI, **21 MCP-инструмент** |
| **Android (ARM64 NPU/GPU)** | `BrazhnichenkoHub-Android-arm64.apk` | Snapdragon Hexagon NPU + Adreno GPU + CPU, плавающий системный ассистент по кнопке питания, офлайн-голос (`Sherpa-ONNX`), домашний виджет и автообновление Android 14–17 |
| **macOS (Apple Silicon M1–M6)** | `BrazhnichenkoHub-macOS-arm64.tar.gz` | Готовый `Brazhnichenko Hub.app` бандл (self-contained, ускорение Apple Metal) в дизайне **Industrial Mono** |
| **Linux (x64)** | `BrazhnichenkoHub-linux-x64.tar.gz` | Self-contained сборка (CUDA / ROCm / Vulkan / CPU) со скриптами `run.sh` и `install-desktop.sh` |
| **Linux (ARM64)** | `BrazhnichenkoHub-linux-arm64.tar.gz` | Self-contained сборка для ARM64 рабочих станций, одноплатников и серверов |

> **Автообновление:** на **Windows** и **Android** новые релизы проверяются и устанавливаются в 1 клик прямо из раздела «Система» через `GitHub Releases`.

---

## Скриншоты (Android · Samsung Galaxy Z Fold · Snapdragon `SM8850`)

<p align="center">
  <img src="docs/screenshots/android-chat.png" width="48%" alt="Чат, источники и 2-панельный режим Industrial Mono" />
  <img src="docs/screenshots/android-context-v5.png" width="48%" alt="Шторка контекста, роли и температуры" />
</p>
<p align="center">
  <img src="docs/screenshots/android-models.png" width="48%" alt="Каталог офлайн-моделей GGUF и Vision" />
  <img src="docs/screenshots/android-assistant-v5.png" width="48%" alt="Системный ассистент и телеметрия устройства" />
</p>

---

## Возможности Desktop: Windows (`desktop/`), macOS и Linux (`crossplatform/`)

- **Два локальных LLM-движка под одной крышей:**
  - **`llama.cpp` (CUDA 12/13, Vulkan для Intel Arc / AMD, Apple Metal, ROCm):** универсальный запуск любых `.gguf` и Vision (`--mmproj` со строгим подбором семейства и размера модели).
  - **⚡ `Strata Engine` (CUDA 12/13, AMD HIP, Apple Metal, Linux Intel SYCL):** турбо-ускорение тяжёлых MoE (`Inkling 2 Mini SQ-10/15`, `Qwen 3.8 Flash Next Coder`, `Qwen 3.6 35B-A3B`) на картах 8–24 ГБ с OpenAI и Anthropic API на одном порту.
- **Чат 2.0 + Поиск в интернете 2.0:** мультисессии, персоны, сворачиваемые `<think>`, Vision (Drag & Drop / `Ctrl+V`), контекстный бесплатный веб-поиск (`Bing + HuggingFace READMEs + GitHub + текст страниц`) с раскрывающимся блоком **`ИСТОЧНИКИ`**.
- **Персональный ассистент ПК (`Alt+Space`):** быстрые заметки `.md` (Obsidian), локальные таймеры, анализ экрана Vision, живой микрофон **Sherpa-ONNX (`GigaAM v2 RU` / `Parakeet v3`)** с авто-стопом тишины и TTS озвучка (**Piper HD**).
- **Фото- и Видео-студия (ComfyUI):** Z-Image Turbo, FLUX 3 Klein (референсы, Inpainting-маска, батч ×4), Qwen-Image 2.1, Wan 2.2 14B FP8 + SVI 2.0 Pro, LTX-2.5 (видео со звуком), ИИ-Режиссёр сценариев и автоматическая выгрузка LLM перед рендером.
- **Советник железа и Поиск Hugging Face:** автоматический разбор GPU/VRAM/RAM (NVIDIA GTX 10 → RTX 50, Apple Silicon M1 → M6, Intel Arc / AMD Vulkan), расчёт рекомендуемого контекста `CTX ~...` и вкладка «★ Топ под мой ПК».

---

## Подключение по MCP (Claude Code, Cursor, Codex CLI, Windsurf, VS Code, Antigravity, Claude Desktop)

В состав Windows-сборки входит нативный MCP-сервер **`LocalAIHub.Mcp.exe`** (JSON-RPC 2.0 over stdio, **21 инструмент**): делегирование кодовых подзадач малой локальной модели (`delegate_to_local_llm`), инспекция API-движка (`get_engine_connection_info`), управление сервисами (`llama.cpp` / `Strata` / `ComfyUI`), диагностика железа, установка моделей с Hugging Face, **Поиск в интернете 2.0**, заметки Obsidian, напоминания, голосовой стек, RAG-база знаний и пайплайны Фото/Видео-историй.

Подключение в **1 клик** доступно во вкладке **«Агенты и API → Кодовый субагент»** (вместе с готовым протоколом `CLAUDE.md` / `AGENTS.md` и CLI-скриптом `local-subagent.py`), либо вручную:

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

Полный справочник всех 19 инструментов и параметров см. в [**docs/MCP.md**](docs/MCP.md).

---

## Ключевые возможности Android (`android/`)

- **Ускорение Qualcomm Hexagon NPU (HTP v73–v85) + Adreno OpenCL GPU + ARM64 CPU** — встроенный `llama.cpp` в изолированном процессе `:llama` через JNI-мост (`libhub_jni.so`), без root и Termux.
- **0% фонового расхода батареи** — авто-выгрузка по таймеру простоя и кнопка **«Освободить RAM»**.
- **Плавающий системный ассистент поверх любых приложений** — удержание кнопки питания открывает компактный оверлей **Industrial Mono** с фоновым прогревом NPU, чтением экрана (`AssistStructure` + Vision), офлайн-диктовкой (**Sherpa-ONNX GigaAM v2**) и TTS.
- **Документы, Vision, веб-поиск и адаптация под Fold** — камера, PDF, `TXT/MD/CSV/JSON`, 2-панельный режим на Fold/планшетах и домашний виджет.

---

## Структура репозитория

```text
brazhnichenko-hub/
├── brazhnichenko-hub.slnx  # Единый solution (.NET 11): Desktop, MCP, CrossPlatform и Tests
├── android/                # Android ARM64 приложение (чистый Android SDK без Gradle: Java + JNI C++ + Web UI)
├── desktop/                # Windows WPF приложение (.NET 11), MCP-сервер (Mcp/), Setup-инсталлятор и скрипты сборки
├── crossplatform/          # Кроссплатформенный локальный хост (.NET 11) для macOS (arm64) и Linux (x64 / arm64)
├── tests/                  # Изолированные xUnit-тесты (LocalAIHub.Tests)
└── docs/                   # Справочник MCP (MCP.md) и графические материалы (screenshots/)
```

---

## Сборка из исходников

### 1. Windows Setup (`LocalAIHub-Setup.exe`), MCP-сервер и тесты
Требуется **.NET 11 SDK**:

```powershell
# Сборка Windows-приложения, MCP-сервера LocalAIHub.Mcp.exe и инсталлятора LocalAIHub-Setup.exe
pwsh -ExecutionPolicy Bypass -File .\desktop\Build-Installer.ps1

# Запуск всех модульных тестов (полностью изолированы в %TEMP%)
dotnet test .\tests\LocalAIHub.Tests\LocalAIHub.Tests.csproj

# Сборка всего решения целиком (Desktop + MCP + CrossPlatform + Tests)
dotnet build .\brazhnichenko-hub.slnx
```

### 2. Android APK (`BrazhnichenkoHub-Android-arm64.apk`)
Сборка работает напрямую на инструментах Android SDK (`aapt2`, `javac`, `d8`, `zipalign`, `apksigner`) без Gradle:

```powershell
pwsh -ExecutionPolicy Bypass -File .\desktop\Build-Android.ps1 -Version "5.4.3"
```

### 3. macOS и Linux архивы
```powershell
# Linux (linux-x64 или linux-arm64)
pwsh -ExecutionPolicy Bypass -File .\desktop\Build-Linux.ps1 -Runtime linux-x64 -Version "5.4.3"
pwsh -ExecutionPolicy Bypass -File .\desktop\Build-Linux.ps1 -Runtime linux-arm64 -Version "5.4.3"

# macOS Apple Silicon (osx-arm64)
pwsh -ExecutionPolicy Bypass -File .\desktop\Build-MacOS.ps1 -Runtime osx-arm64 -Version "5.4.3"
```

---

## Лицензия

Проект распространяется под лицензией [MIT](LICENSE).
