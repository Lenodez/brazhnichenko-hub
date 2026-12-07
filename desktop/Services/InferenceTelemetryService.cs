using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace LocalAIHub.Services;

public sealed record InferenceRequestSample(
    string Id,
    DateTimeOffset Timestamp,
    int PromptTokens,
    int ReusedTokens,
    int OutputTokens,
    double DecodeTokPerSec,
    double PrefillTokPerSec,
    double DurationSeconds,
    int DraftsOffered,
    int DraftsAccepted,
    string FinishReason)
{
    public double? KvReusePercent =>
        PromptTokens > 0 ? Math.Clamp(ReusedTokens * 100.0 / PromptTokens, 0, 100) : null;

    public double? DraftAcceptPercent =>
        DraftsOffered > 0 ? Math.Clamp(DraftsAccepted * 100.0 / DraftsOffered, 0, 100) : null;
}

public sealed record InferenceTelemetrySnapshot(
    bool Online,
    string EngineKind,                  // "strata" | "llama" | "offline"
    string ModelName,
    int MaxContext,
    bool IsGenerating,
    string Phase,                       // "thinking" | "generating" | "prefill" | "idle" | "offline"
    int ActivePromptTokens,
    int ActiveReusedTokens,
    int ActiveGeneratedTokens,
    int ActiveMaxTokens,
    double LiveTokPerSec,
    double MeanTokPerSec,
    double PrefillTokPerSec,
    double? KvReusePercent,
    double? KvCacheUsagePercent,
    double? DraftAcceptPercent,
    long TotalRequests,
    long TotalPromptTokens,
    long TotalOutputTokens,
    IReadOnlyList<double> TokPerSecHistory,
    IReadOnlyList<InferenceRequestSample> RecentRequests)
{
    public static readonly InferenceTelemetrySnapshot Offline = new(
        Online: false,
        EngineKind: "offline",
        ModelName: "",
        MaxContext: 0,
        IsGenerating: false,
        Phase: "offline",
        ActivePromptTokens: 0,
        ActiveReusedTokens: 0,
        ActiveGeneratedTokens: 0,
        ActiveMaxTokens: 0,
        LiveTokPerSec: 0,
        MeanTokPerSec: 0,
        PrefillTokPerSec: 0,
        KvReusePercent: null,
        KvCacheUsagePercent: null,
        DraftAcceptPercent: null,
        TotalRequests: 0,
        TotalPromptTokens: 0,
        TotalOutputTokens: 0,
        TokPerSecHistory: [],
        RecentRequests: []);
}

/// <summary>
/// Polls live inference speed and request telemetry directly from the running local LLM engine
/// (Strata JSON /metrics or llama.cpp Prometheus /metrics) regardless of which external client
/// (OpenCode, pi, Aider, Claude Code, built-in chat, Alt+Space, MCP) is sending requests.
/// </summary>
public sealed class InferenceTelemetryService
{
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromMilliseconds(1500)
    };

    private double? _lastLlamaPredictedTotal;
    private DateTime _lastLlamaSampleUtc;
    private int _lastLlamaPort;
    private int _cachedLlamaNCtx;
    private int _cachedLlamaNCtxPort;
    private DateTime _cachedLlamaNCtxUtc;

    public async Task<InferenceTelemetrySnapshot> QueryAsync(
        int port,
        string? fallbackModelName = null,
        CancellationToken ct = default)
    {
        if (port <= 0) return InferenceTelemetrySnapshot.Offline;

        try
        {
            using var resp = await SharedHttp.GetAsync($"http://127.0.0.1:{port}/metrics", ct);
            if (!resp.IsSuccessStatusCode)
            {
                ResetLlamaDelta();
                return InferenceTelemetrySnapshot.Offline;
            }

            string body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body))
                return InferenceTelemetrySnapshot.Offline;

            string trimmed = body.TrimStart();
            if (trimmed.StartsWith('{'))
            {
                ResetLlamaDelta();
                return ParseStrataMetricsJson(trimmed) ?? InferenceTelemetrySnapshot.Offline;
            }

            if (trimmed.Contains("llamacpp:", StringComparison.Ordinal))
            {
                DateTime nowUtc = DateTime.UtcNow;
                double? prevTokens = _lastLlamaPort == port ? _lastLlamaPredictedTotal : null;
                double? elapsedSec = prevTokens.HasValue ? (nowUtc - _lastLlamaSampleUtc).TotalSeconds : null;

                int nCtx = await GetCachedLlamaContextAsync(port, nowUtc, ct);
                var snap = ParseLlamaPrometheusMetrics(trimmed, fallbackModelName, prevTokens, elapsedSec, knownContextSize: nCtx);
                if (snap is not null)
                {
                    _lastLlamaPort = port;
                    _lastLlamaPredictedTotal = snap.TotalOutputTokens;
                    _lastLlamaSampleUtc = nowUtc;
                    return snap;
                }
            }
        }
        catch
        {
            ResetLlamaDelta();
        }

        return InferenceTelemetrySnapshot.Offline;
    }

    private async Task<int> GetCachedLlamaContextAsync(int port, DateTime nowUtc, CancellationToken ct)
    {
        if (_cachedLlamaNCtxPort == port && _cachedLlamaNCtx >= 4096 && (nowUtc - _cachedLlamaNCtxUtc).TotalSeconds < 30)
            return _cachedLlamaNCtx;

        try
        {
            using var propsResp = await SharedHttp.GetAsync($"http://127.0.0.1:{port}/props", ct);
            if (propsResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await propsResp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("default_generation_settings", out var dgs)
                    && dgs.ValueKind == JsonValueKind.Object
                    && dgs.TryGetProperty("n_ctx", out var ctxEl)
                    && ctxEl.TryGetInt32(out int ctx) && ctx >= 4096)
                {
                    _cachedLlamaNCtx = ctx;
                    _cachedLlamaNCtxPort = port;
                    _cachedLlamaNCtxUtc = nowUtc;
                    return ctx;
                }
            }
        }
        catch { }

        return _cachedLlamaNCtxPort == port ? _cachedLlamaNCtx : 0;
    }

    private void ResetLlamaDelta()
    {
        _lastLlamaPredictedTotal = null;
        _lastLlamaPort = 0;
        _cachedLlamaNCtx = 0;
        _cachedLlamaNCtxPort = 0;
    }

    public static InferenceTelemetrySnapshot? ParseStrataMetricsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string modelName = "";
            int maxContext = 0;
            if (root.TryGetProperty("engine", out var eng) && eng.ValueKind == JsonValueKind.Object)
            {
                modelName = ReadString(eng, "model");
                maxContext = ReadInt(eng, "max_context");
            }

            bool isGenerating = false;
            string phase = "idle";
            int activePrompt = 0;
            int activeReused = 0;
            int activeGen = 0;
            int activeMax = 0;
            double liveTokS = 0;
            double meanTokS = 0;
            double prefillTokS = 0;

            if (root.TryGetProperty("live", out var live) && live.ValueKind == JsonValueKind.Object)
            {
                string state = ReadString(live, "state").ToLowerInvariant();
                string rawPhase = ReadString(live, "phase").ToLowerInvariant();
                isGenerating = state is "generating" or "prefill" or "reading" or "running" or "busy"
                    || (!string.IsNullOrEmpty(rawPhase) && rawPhase != "idle");
                phase = isGenerating
                    ? (!string.IsNullOrEmpty(rawPhase) ? rawPhase : state)
                    : "idle";

                activePrompt = ReadInt(live, "prompt_tokens");
                activeReused = ReadInt(live, "reused");
                activeGen = ReadInt(live, "generated");
                activeMax = ReadInt(live, "max_tokens");
                liveTokS = ReadDouble(live, "tok_s");
                meanTokS = ReadDouble(live, "tok_s_mean");
                prefillTokS = ReadDouble(live, "prefill_tok_s_mean");
            }

            long totalReq = 0;
            long totalPrompt = 0;
            long totalReused = 0;
            long totalOutput = 0;
            double totalPromptMs = 0;
            double totalDecodeMs = 0;
            long totalDraftsOffered = 0;
            long totalDraftsAccepted = 0;

            if (root.TryGetProperty("totals", out var totals) && totals.ValueKind == JsonValueKind.Object)
            {
                totalReq = ReadLong(totals, "requests");
                totalPrompt = ReadLong(totals, "prompt_tokens");
                totalReused = ReadLong(totals, "reused");
                totalOutput = ReadLong(totals, "output_tokens");
                totalPromptMs = ReadDouble(totals, "prompt_ms");
                totalDecodeMs = ReadDouble(totals, "decode_ms");
                totalDraftsOffered = ReadLong(totals, "drafts_offered");
                totalDraftsAccepted = ReadLong(totals, "drafts_accepted");
            }

            var tokHistory = new List<double>();
            double latestHistoryPrefill = 0;
            if (root.TryGetProperty("history", out var hist) && hist.ValueKind == JsonValueKind.Object)
            {
                if (hist.TryGetProperty("tok_s", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v) && double.IsFinite(v) && v >= 0)
                            tokHistory.Add(v);
                    }
                }
                if (hist.TryGetProperty("prefill_tok_s_mean", out var parr) && parr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in parr.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v) && double.IsFinite(v) && v > 0.05)
                            latestHistoryPrefill = v;
                    }
                }
            }

            var recentRequests = new List<InferenceRequestSample>();
            if (root.TryGetProperty("requests", out var reqs) && reqs.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in reqs.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    string id = ReadString(el, "id");
                    double ts = ReadDouble(el, "time");
                    DateTimeOffset dto = ts > 1_000_000
                        ? DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000.0)).ToLocalTime()
                        : DateTimeOffset.Now;
                    int pTok = ReadInt(el, "prompt_tokens");
                    int rTok = ReadInt(el, "reused");
                    int oTok = ReadInt(el, "output_tokens");
                    double pMs = ReadDouble(el, "prompt_ms");
                    double dMs = ReadDouble(el, "decode_ms");
                    double dTps = ReadDouble(el, "decode_tok_s");
                    if (dTps <= 0 && oTok > 0 && dMs > 0)
                        dTps = oTok / (dMs / 1000.0);
                    double pTps = pTok > 0 && pMs > 0
                        ? Math.Max(1, pTok - rTok) / (pMs / 1000.0)
                        : 0;
                    double durS = ReadDouble(el, "duration_s");
                    int dOff = ReadInt(el, "drafts_offered");
                    int dAcc = ReadInt(el, "drafts_accepted");
                    string finish = ReadString(el, "finish");

                    recentRequests.Add(new InferenceRequestSample(
                        id, dto, pTok, rTok, oTok,
                        Math.Round(dTps, 1),
                        Math.Round(pTps, 1),
                        Math.Round(durS, 1),
                        dOff, dAcc, finish));
                }

                recentRequests = recentRequests
                    .OrderByDescending(r => r.Timestamp)
                    .Take(6)
                    .ToList();
            }

            var latestReq = recentRequests.FirstOrDefault();

            if (meanTokS <= 0.05)
            {
                if (latestReq is not null && latestReq.DecodeTokPerSec > 0)
                    meanTokS = latestReq.DecodeTokPerSec;
                else if (totalOutput > 0 && totalDecodeMs > 0)
                    meanTokS = totalOutput / (totalDecodeMs / 1000.0);
            }

            if (prefillTokS <= 0.05)
            {
                if (latestHistoryPrefill > 0.05)
                    prefillTokS = latestHistoryPrefill;
                else if (latestReq is not null && latestReq.PrefillTokPerSec > 0)
                    prefillTokS = latestReq.PrefillTokPerSec;
                else if (totalPrompt > 0 && totalPromptMs > 0)
                    prefillTokS = totalPrompt / (totalPromptMs / 1000.0);
            }

            double? kvReusePct = null;
            if (isGenerating && activePrompt > 0)
                kvReusePct = Math.Clamp(activeReused * 100.0 / activePrompt, 0, 100);
            else if (latestReq?.KvReusePercent is double lkv)
                kvReusePct = lkv;
            else if (totalPrompt > 0)
                kvReusePct = Math.Clamp(totalReused * 100.0 / totalPrompt, 0, 100);

            double? draftAcceptPct = null;
            if (totalDraftsOffered > 0)
                draftAcceptPct = Math.Clamp(totalDraftsAccepted * 100.0 / totalDraftsOffered, 0, 100);
            else if (latestReq?.DraftAcceptPercent is double lda)
                draftAcceptPct = lda;

            return new InferenceTelemetrySnapshot(
                Online: true,
                EngineKind: "strata",
                ModelName: modelName,
                MaxContext: maxContext,
                IsGenerating: isGenerating,
                Phase: phase,
                ActivePromptTokens: activePrompt,
                ActiveReusedTokens: activeReused,
                ActiveGeneratedTokens: activeGen,
                ActiveMaxTokens: activeMax,
                LiveTokPerSec: Math.Round(liveTokS, 1),
                MeanTokPerSec: Math.Round(meanTokS, 1),
                PrefillTokPerSec: Math.Round(prefillTokS, 1),
                KvReusePercent: kvReusePct.HasValue ? Math.Round(kvReusePct.Value, 1) : null,
                KvCacheUsagePercent: null,
                DraftAcceptPercent: draftAcceptPct.HasValue ? Math.Round(draftAcceptPct.Value, 1) : null,
                TotalRequests: totalReq,
                TotalPromptTokens: totalPrompt,
                TotalOutputTokens: totalOutput,
                TokPerSecHistory: tokHistory,
                RecentRequests: recentRequests);
        }
        catch
        {
            return null;
        }
    }

    public static InferenceTelemetrySnapshot? ParseLlamaPrometheusMetrics(
        string text,
        string? fallbackModelName = null,
        double? previousTokensPredicted = null,
        double? elapsedSeconds = null,
        int knownContextSize = 0)
    {
        if (string.IsNullOrWhiteSpace(text) || !text.Contains("llamacpp:", StringComparison.Ordinal))
            return null;

        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            int sep = line.IndexOfAny([' ', '\t']);
            if (sep <= 0) continue;

            string metricKey = line[..sep];
            int brace = metricKey.IndexOf('{');
            if (brace >= 0) metricKey = metricKey[..brace];

            string valStr = line[(sep + 1)..].Trim();
            int nextSpace = valStr.IndexOfAny([' ', '\t']);
            if (nextSpace > 0) valStr = valStr[..nextSpace];

            if (double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v))
                values[metricKey] = v;
        }

        if (values.Count == 0) return null;

        double processing = values.GetValueOrDefault("llamacpp:requests_processing");
        double deferred = values.GetValueOrDefault("llamacpp:requests_deferred");
        double predictedTotal = values.GetValueOrDefault("llamacpp:tokens_predicted_total");
        double predictedSecTotal = values.GetValueOrDefault("llamacpp:tokens_predicted_seconds_total");
        double promptTotal = values.GetValueOrDefault("llamacpp:prompt_tokens_total");
        double promptCachedTotal = values.GetValueOrDefault("llamacpp:prompt_tokens_cached_total");
        double promptSecTotal = values.GetValueOrDefault("llamacpp:prompt_seconds_total");
        double predictedTps = values.GetValueOrDefault("llamacpp:predicted_tokens_seconds");
        double promptTps = values.GetValueOrDefault("llamacpp:prompt_tokens_seconds");
        double kvRatio = values.TryGetValue("llamacpp:kv_cache_usage_ratio", out double kv) ? kv : -1;

        // Newer llama-server builds report 0 in gauge *_tokens_seconds when idle; derive session average from totals.
        if (predictedTps <= 0.05 && predictedTotal > 0 && predictedSecTotal > 0.05)
            predictedTps = predictedTotal / predictedSecTotal;
        if (promptTps <= 0.05 && promptTotal > 0 && promptSecTotal > 0.05)
            promptTps = promptTotal / promptSecTotal;

        // NOTE: llamacpp:n_tokens_max is the largest observed sequence length, NOT the server's n_ctx!
        // Only use the true n_ctx retrieved from /props (knownContextSize).
        int nCtx = knownContextSize >= 4096 ? knownContextSize : 0;

        double liveTps = 0;
        if (previousTokensPredicted.HasValue && elapsedSeconds is > 0.2)
        {
            double delta = predictedTotal - previousTokensPredicted.Value;
            if (delta > 0)
                liveTps = delta / elapsedSeconds.Value;
        }

        bool isGenerating = processing > 0.5 || deferred > 0.5 || liveTps > 0.1;
        if (isGenerating && liveTps <= 0.05 && predictedTps > 0.05)
            liveTps = predictedTps;

        string phase = isGenerating ? "generating" : "idle";
        double? kvUsagePct = kvRatio >= 0 ? Math.Round(Math.Clamp(kvRatio * 100.0, 0, 100), 1) : null;
        double? kvReusePct = (promptTotal + promptCachedTotal) > 0 && promptCachedTotal > 0
            ? Math.Round(Math.Clamp(promptCachedTotal * 100.0 / (promptTotal + promptCachedTotal), 0, 100), 1)
            : null;

        return new InferenceTelemetrySnapshot(
            Online: true,
            EngineKind: "llama",
            ModelName: fallbackModelName ?? "",
            MaxContext: nCtx,
            IsGenerating: isGenerating,
            Phase: phase,
            ActivePromptTokens: 0,
            ActiveReusedTokens: 0,
            ActiveGeneratedTokens: 0,
            ActiveMaxTokens: 0,
            LiveTokPerSec: Math.Round(liveTps, 1),
            MeanTokPerSec: Math.Round(predictedTps, 1),
            PrefillTokPerSec: Math.Round(promptTps, 1),
            KvReusePercent: kvReusePct,
            KvCacheUsagePercent: kvUsagePct,
            DraftAcceptPercent: null,
            TotalRequests: 0,
            TotalPromptTokens: (long)Math.Round(promptTotal + promptCachedTotal),
            TotalOutputTokens: (long)Math.Round(predictedTotal),
            TokPerSecHistory: [],
            RecentRequests: []);
    }

    private static string ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";

    private static int ReadInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int i)) return i;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d)) return (int)Math.Round(d);
        return 0;
    }

    private static long ReadLong(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long l)) return l;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d)) return (long)Math.Round(d);
        return 0;
    }

    private static double ReadDouble(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return 0;
        return el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d) && double.IsFinite(d)
            ? d
            : 0;
    }
}
