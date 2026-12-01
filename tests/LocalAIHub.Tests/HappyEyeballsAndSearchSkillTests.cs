using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class HappyEyeballsAndSearchSkillTests
{
    [Fact]
    public void HappyEyeballs_OrderAddresses_InterleavesIpv4FirstAndDeduplicates()
    {
        IPAddress[] dns =
        [
            IPAddress.Parse("2600:9000:2150:1::1"),
            IPAddress.Parse("2600:9000:2150:2::1"),
            IPAddress.Parse("2600:9000:2150:3::1"),
            IPAddress.Parse("18.160.10.1"),
            IPAddress.Parse("18.160.10.2"),
            IPAddress.Parse("18.160.10.1"), // duplicate
            IPAddress.Parse("::ffff:18.160.10.3") // IPv4-mapped IPv6 -> normalized to IPv4
        ];

        var ordered = HappyEyeballsHttp.OrderAddresses(dns, preferIpv4: true);

        Assert.Equal(6, ordered.Count);
        Assert.Equal(IPAddress.Parse("18.160.10.1"), ordered[0]);
        Assert.Equal(IPAddress.Parse("2600:9000:2150:1::1"), ordered[1]);
        Assert.Equal(IPAddress.Parse("18.160.10.2"), ordered[2]);
        Assert.Equal(IPAddress.Parse("2600:9000:2150:2::1"), ordered[3]);
        Assert.Equal(IPAddress.Parse("18.160.10.3"), ordered[4]);
        Assert.Equal(IPAddress.Parse("2600:9000:2150:3::1"), ordered[5]);
    }

    [Fact]
    public void HappyEyeballs_OrderAddresses_SupportsIpv6OnlyHosts()
    {
        IPAddress[] dns =
        [
            IPAddress.Parse("2606:4700:4700::1111"),
            IPAddress.Parse("2606:4700:4700::1001")
        ];

        var ordered = HappyEyeballsHttp.OrderAddresses(dns, preferIpv4: true);
        Assert.Equal(2, ordered.Count);
        Assert.All(ordered, ip => Assert.Equal(AddressFamily.InterNetworkV6, ip.AddressFamily));
    }

    [Fact]
    public async Task HappyEyeballs_Handler_ConnectsToLocalTcpListenerAndEnforcesIpValidator()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // 1. Validator blocking loopback must reject connection before opening socket
        using var blockedHandler = HappyEyeballsHttp.CreateHandler(
            connectTimeout: TimeSpan.FromSeconds(2),
            ipValidator: ip => !DesktopWebSearchService.IsPrivateOrDisallowedIp(ip));
        using var blockedHttp = new HttpClient(blockedHandler) { Timeout = TimeSpan.FromSeconds(3) };
        await Assert.ThrowsAsync<HttpRequestException>(() => blockedHttp.GetAsync($"http://127.0.0.1:{port}/test"));

        // 2. Normal handler connects cleanly to IPv4 loopback
        var acceptTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buf = new byte[512];
            _ = await stream.ReadAsync(buf);
            byte[] resp = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray();
            await stream.WriteAsync(resp);
        });

        using var okHandler = HappyEyeballsHttp.CreateHandler(connectTimeout: TimeSpan.FromSeconds(2));
        using var okHttp = new HttpClient(okHandler) { Timeout = TimeSpan.FromSeconds(3) };
        string body = await okHttp.GetStringAsync($"http://127.0.0.1:{port}/ok");
        Assert.Equal("OK", body);
        await acceptTask;
    }

    [Fact]
    public void WebSearchSkill_ExtractsXmlAndToolCallJsonQueriesCleanly()
    {
        var xmlCall = WebSearchSkillService.TryExtractSearchCall("<web_search>  NVIDIA RTX 5090 specs 2026  </web_search>");
        Assert.NotNull(xmlCall);
        Assert.Equal("NVIDIA RTX 5090 specs 2026", xmlCall!.Query);
        Assert.Equal("", xmlCall.TextBeforeCall);

        var qwenCall = WebSearchSkillService.TryExtractSearchCall(
            "<tool_call>{\"name\":\"web_search\",\"arguments\":{\"query\":\"Inkling 2 Mini Strata benchmarks\"}}</tool_call>");
        Assert.NotNull(qwenCall);
        Assert.Equal("Inkling 2 Mini Strata benchmarks", qwenCall!.Query);

        // Normal answer without search tags must return null
        Assert.Null(WebSearchSkillService.TryExtractSearchCall("На экране показан Brazhnichenko Hub с тремя сервисами."));
    }

    [Fact]
    public void WebSearchSkill_PendingTagDetection_DoesNotDelayNormalText()
    {
        // Normal Russian/English text -> never buffered
        Assert.False(WebSearchSkillService.IsPotentialPendingSearchTag("Привет! На экране открыт Хаб."));
        Assert.False(WebSearchSkillService.IsPotentialPendingSearchTag("1. Локальная LLM"));
        Assert.False(WebSearchSkillService.IsPotentialPendingSearchTag("<b>bold</b>"));

        // Partial opening <web_search or <tool_call -> held cleanly until closed
        Assert.True(WebSearchSkillService.IsPotentialPendingSearchTag("<"));
        Assert.True(WebSearchSkillService.IsPotentialPendingSearchTag("<web_"));
        Assert.True(WebSearchSkillService.IsPotentialPendingSearchTag("<web_search>rtx 5090"));
        Assert.True(WebSearchSkillService.IsPotentialPendingSearchTag("Ищу... <web_search>rtx 5090"));
        Assert.True(WebSearchSkillService.IsPotentialPendingSearchTag("<tool_call>{\"name\":\"web_search\""));

        // Once closed -> no longer pending
        Assert.False(WebSearchSkillService.IsPotentialPendingSearchTag("<web_search>rtx 5090</web_search>"));
    }

    [Fact]
    public void WebSearchSkill_PromptForbidsSearchingGreetingsAndScreenOnlyQuestions()
    {
        string prompt = WebSearchSkillService.BuildSkillSystemPrompt(hasImageAttached: true);
        Assert.Contains("<web_search>", prompt);
        Assert.Contains("НЕ вызывай поиск", prompt);
        Assert.Contains("приложен снимок экрана", prompt);
    }

    [Fact]
    public void WebSearchSkill_MergeResponses_DeduplicatesUrlsAcrossRounds()
    {
        var r1 = new DesktopSearchResponse("Bing", "", [
            new DesktopSearchResult("A", "https://example.com/a", "snA"),
            new DesktopSearchResult("B", "https://example.com/b", "snB")
        ], "query one");
        var r2 = new DesktopSearchResponse("GitHub", "", [
            new DesktopSearchResult("B dup", "https://example.com/b", "snB2"),
            new DesktopSearchResult("C", "https://example.com/c", "snC")
        ], "query two");

        var merged = WebSearchSkillService.MergeResponses([r1, r2]);
        Assert.Equal(3, merged.Results.Count);
        Assert.Equal("Bing + GitHub", merged.Provider);
        Assert.Equal("query one · query two", merged.EffectiveQuery);
    }

    [Fact]
    public void SeeScreenSkill_ExtractsSelfClosingPairedAndJsonTags()
    {
        var sc1 = WebSearchSkillService.TryExtractSkillCall("<see_screen/>", allowWebSearch: true, allowSeeScreen: true);
        Assert.NotNull(sc1);
        Assert.Equal(AgentSkillKind.SeeScreen, sc1!.Kind);

        var sc2 = WebSearchSkillService.TryExtractSkillCall("<see_screen></see_screen>", allowWebSearch: true, allowSeeScreen: true);
        Assert.NotNull(sc2);
        Assert.Equal(AgentSkillKind.SeeScreen, sc2!.Kind);

        var sc3 = WebSearchSkillService.TryExtractSkillCall("<tool_call>{\"name\":\"see_screen\",\"arguments\":{}}</tool_call>", allowWebSearch: true, allowSeeScreen: true);
        Assert.NotNull(sc3);
        Assert.Equal(AgentSkillKind.SeeScreen, sc3!.Kind);

        // Pending prefix buffering for <see_screen
        Assert.True(WebSearchSkillService.IsPotentialPendingSkillTag("<see_"));
        Assert.False(WebSearchSkillService.IsPotentialPendingSkillTag("<see_screen/>"));
        Assert.Equal("Ответ без тегов", WebSearchSkillService.StripSkillTags("<see_screen/> Ответ без тегов"));

        // Prompt includes both skills when available
        string dualPrompt = WebSearchSkillService.BuildSkillsSystemPrompt(webSkillEnabled: true, screenSkillAvailable: true, screenAlreadyAttached: false);
        Assert.Contains("<see_screen/>", dualPrompt);
        Assert.Contains("<web_search>", dualPrompt);
    }
}
