using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public class InferenceTelemetryTests
{
    private const string SampleStrataLiveJson = """
        {
          "engine": {
            "model": "Qwen4-35B-A3B-Balanced.strata",
            "max_context": 131072,
            "backend": "cuda"
          },
          "live": {
            "state": "generating",
            "phase": "thinking",
            "prompt_tokens": 5780,
            "reused": 5750,
            "generated": 4621,
            "max_tokens": 8192,
            "tok_s": 17.8,
            "tok_s_mean": 17.2,
            "prefill_tok_s_mean": 316.2
          },
          "totals": {
            "requests": 5,
            "prompt_tokens": 6888,
            "reused": 366,
            "output_tokens": 6988,
            "prompt_ms": 42444.1,
            "decode_ms": 370446.2,
            "drafts_offered": 5306,
            "drafts_accepted": 3502
          },
          "history": {
            "tok_s": [15.1, 16.4, 17.8, 21.5],
            "prefill_tok_s_mean": [0.0, null, 316.2]
          },
          "requests": [
            {
              "id": "old1",
              "time": 1796591686.0,
              "duration_s": 6.7,
              "finish": "stop",
              "prompt_tokens": 478,
              "reused": 0,
              "output_tokens": 50,
              "prompt_ms": 1612.4,
              "decode_ms": 4948.6,
              "decode_tok_s": 10.1,
              "drafts_offered": 43,
              "drafts_accepted": 19
            },
            {
              "id": "new1",
              "time": 1796591788.4,
              "duration_s": 416.9,
              "finish": "stop",
              "prompt_tokens": 5780,
              "reused": 5750,
              "output_tokens": 6625,
              "prompt_ms": 46402.6,
              "decode_ms": 370446.2,
              "decode_tok_s": 17.8,
              "drafts_offered": 5306,
              "drafts_accepted": 3502
            }
          ]
        }
        """;

    private const string SampleLlamaPrometheus = """
        # HELP llamacpp:prompt_tokens_total Number of prompt tokens processed.
        # TYPE llamacpp:prompt_tokens_total counter
        llamacpp:prompt_tokens_total 12400
        # HELP llamacpp:tokens_predicted_total Number of generation tokens processed.
        # TYPE llamacpp:tokens_predicted_total counter
        llamacpp:tokens_predicted_total 1540
        llamacpp:prompt_tokens_seconds 412.5
        llamacpp:predicted_tokens_seconds 38.4
        llamacpp:requests_processing 1
        llamacpp:requests_deferred 0
        llamacpp:kv_cache_usage_ratio 0.425
        llamacpp:n_tokens_max 32768
        """;

    [Fact]
    public void ParseStrataMetricsJson_ExtractsLiveSpeedKvReuseMtpAndSortedRequests()
    {
        var snap = InferenceTelemetryService.ParseStrataMetricsJson(SampleStrataLiveJson);
        Assert.NotNull(snap);
        Assert.True(snap!.Online);
        Assert.Equal("strata", snap.EngineKind);
        Assert.Equal("Qwen4-35B-A3B-Balanced.strata", snap.ModelName);
        Assert.Equal(131072, snap.MaxContext);
        Assert.True(snap.IsGenerating);
        Assert.Equal("thinking", snap.Phase);
        Assert.Equal(17.8, snap.LiveTokPerSec);
        Assert.Equal(17.2, snap.MeanTokPerSec);
        Assert.Equal(316.2, snap.PrefillTokPerSec);
        Assert.Equal(4621, snap.ActiveGeneratedTokens);
        Assert.Equal(8192, snap.ActiveMaxTokens);
        Assert.NotNull(snap.KvReusePercent);
        Assert.InRange(snap.KvReusePercent!.Value, 99.0, 100.0);
        Assert.NotNull(snap.DraftAcceptPercent);
        Assert.InRange(snap.DraftAcceptPercent!.Value, 65.5, 66.5);
        Assert.Equal(5, snap.TotalRequests);
        Assert.Equal(6988, snap.TotalOutputTokens);
        Assert.Equal(4, snap.TokPerSecHistory.Count);

        // Recent requests must be ordered newest-first
        Assert.Equal(2, snap.RecentRequests.Count);
        Assert.Equal("new1", snap.RecentRequests[0].Id);
        Assert.Equal(17.8, snap.RecentRequests[0].DecodeTokPerSec);
        Assert.Equal("old1", snap.RecentRequests[1].Id);
    }

    [Fact]
    public void ParseStrataMetricsJson_IdleFallsBackToLatestRequestSpeed()
    {
        string idleJson = """
            {
              "engine": { "model": "Inkling-2-Mini-SQ-15.strata", "max_context": 32768 },
              "live": { "state": "idle", "tok_s": 0.0, "tok_s_mean": 0.0, "prefill_tok_s_mean": 0.0 },
              "totals": { "requests": 1, "prompt_tokens": 200, "reused": 100, "output_tokens": 120, "prompt_ms": 500.0, "decode_ms": 2000.0 },
              "requests": [
                { "id": "r1", "time": 1796591000.0, "duration_s": 2.5, "finish": "stop", "prompt_tokens": 200, "reused": 100, "output_tokens": 120, "prompt_ms": 500.0, "decode_ms": 2000.0, "decode_tok_s": 60.0 }
              ]
            }
            """;

        var snap = InferenceTelemetryService.ParseStrataMetricsJson(idleJson);
        Assert.NotNull(snap);
        Assert.True(snap!.Online);
        Assert.False(snap.IsGenerating);
        Assert.Equal("idle", snap.Phase);
        Assert.Equal(60.0, snap.MeanTokPerSec);
        Assert.Equal(200.0, snap.PrefillTokPerSec);
        Assert.Equal(50.0, snap.KvReusePercent);
    }

    [Fact]
    public void ParseLlamaPrometheusMetrics_ParsesActiveAndComputesLiveDelta()
    {
        // Delta: +40 tokens over 1.0s => 40.0 tok/s live speed; MaxContext comes from /props, NEVER n_tokens_max!
        var snap = InferenceTelemetryService.ParseLlamaPrometheusMetrics(
            SampleLlamaPrometheus,
            fallbackModelName: "Qwen3.6-35B-A3B.gguf",
            previousTokensPredicted: 1500,
            elapsedSeconds: 1.0,
            knownContextSize: 131072);

        Assert.NotNull(snap);
        Assert.True(snap!.Online);
        Assert.Equal("llama", snap.EngineKind);
        Assert.Equal("Qwen3.6-35B-A3B.gguf", snap.ModelName);
        Assert.Equal(131072, snap.MaxContext);
        Assert.True(snap.IsGenerating);
        Assert.Equal("generating", snap.Phase);
        Assert.Equal(40.0, snap.LiveTokPerSec);
        Assert.Equal(38.4, snap.MeanTokPerSec);
        Assert.Equal(412.5, snap.PrefillTokPerSec);
        Assert.Equal(42.5, snap.KvCacheUsagePercent);
        Assert.Equal(1540, snap.TotalOutputTokens);
        Assert.Equal(12400, snap.TotalPromptTokens);

        // Idle llama-server with zero gauges derives decode/prefill speed and KV reuse from cumulative counters
        string idleLlama = """
            llamacpp:prompt_tokens_total 6859
            llamacpp:prompt_tokens_cached_total 3336
            llamacpp:prompt_seconds_total 16.6513
            llamacpp:tokens_predicted_total 2500
            llamacpp:tokens_predicted_seconds_total 69.03
            llamacpp:n_tokens_max 9356
            llamacpp:prompt_tokens_seconds 0
            llamacpp:predicted_tokens_seconds 0
            llamacpp:requests_processing 0
            """;
        var idleSnap = InferenceTelemetryService.ParseLlamaPrometheusMetrics(idleLlama, "Qwen4-IQ4_XS.gguf", knownContextSize: 131072);
        Assert.NotNull(idleSnap);
        Assert.Equal(131072, idleSnap!.MaxContext);
        Assert.InRange(idleSnap.MeanTokPerSec, 36.0, 36.5);
        Assert.InRange(idleSnap.PrefillTokPerSec, 411.0, 413.0);
        Assert.NotNull(idleSnap.KvReusePercent);
        Assert.InRange(idleSnap.KvReusePercent!.Value, 32.0, 33.5);

        // Without knownContextSize, n_tokens_max must NOT leak into MaxContext
        var noCtxSnap = InferenceTelemetryService.ParseLlamaPrometheusMetrics(idleLlama);
        Assert.Equal(0, noCtxSnap!.MaxContext);

        // Non-llama text returns null
        Assert.Null(InferenceTelemetryService.ParseLlamaPrometheusMetrics("<html>not prometheus</html>"));
    }
}
