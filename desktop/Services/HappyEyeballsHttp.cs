using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace LocalAIHub.Services;

/// <summary>
/// RFC 8305 Happy Eyeballs SocketsHttpHandler factory.
/// Fixes the classic .NET HttpClient 15s timeout bug on dual-stack / VPN networks where IPv6 AAAA
/// records exist (e.g. huggingface.co returns 8 AAAA + 4 A records) but IPv6 routing hangs or drops.
/// Interleaves IPv4 and IPv6 candidates and races them with a 250ms stagger so the fastest reachable
/// address family wins immediately while losing sockets are cleanly canceled and disposed.
/// </summary>
public static class HappyEyeballsHttp
{
    private const int StaggerDelayMs = 250;
    private const int MaxCandidates = 8;

    /// <summary>
    /// Interleaves IPv4 and IPv6 addresses so both families are tried quickly (RFC 8305).
    /// Defaults to IPv4-first to avoid broken VPN IPv6 routes while still supporting IPv6-only hosts.
    /// </summary>
    public static IReadOnlyList<IPAddress> OrderAddresses(IEnumerable<IPAddress> resolved, bool preferIpv4 = true)
    {
        var seen = new HashSet<IPAddress>();
        var v4 = new List<IPAddress>();
        var v6 = new List<IPAddress>();

        foreach (var raw in resolved)
        {
            if (raw is null) continue;
            var ip = raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4() : raw;
            if (!seen.Add(ip)) continue;

            if (ip.AddressFamily == AddressFamily.InterNetwork) v4.Add(ip);
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6) v6.Add(ip);
        }

        var first = preferIpv4 ? v4 : v6;
        var second = preferIpv4 ? v6 : v4;
        var ordered = new List<IPAddress>(first.Count + second.Count);

        int max = Math.Max(first.Count, second.Count);
        for (int i = 0; i < max && ordered.Count < MaxCandidates; i++)
        {
            if (i < first.Count && ordered.Count < MaxCandidates)
                ordered.Add(first[i]);
            if (i < second.Count && ordered.Count < MaxCandidates)
                ordered.Add(second[i]);
        }

        return ordered;
    }

    public static SocketsHttpHandler CreateHandler(
        TimeSpan? connectTimeout = null,
        TimeSpan? pooledConnectionLifetime = null,
        bool allowAutoRedirect = true,
        DecompressionMethods automaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        bool preferIpv4 = true,
        Func<IPAddress, bool>? ipValidator = null)
    {
        var effectiveConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
        var perAttemptTimeout = effectiveConnectTimeout < TimeSpan.FromSeconds(4)
            ? effectiveConnectTimeout
            : TimeSpan.FromSeconds(4);

        return new SocketsHttpHandler
        {
            ConnectTimeout = effectiveConnectTimeout,
            PooledConnectionLifetime = pooledConnectionLifetime ?? TimeSpan.FromMinutes(2),
            AllowAutoRedirect = allowAutoRedirect,
            AutomaticDecompression = automaticDecompression,
            ConnectCallback = (context, ct) => ConnectHappyEyeballsAsync(
                context,
                preferIpv4,
                perAttemptTimeout,
                ipValidator,
                ct)
        };
    }

    private static async ValueTask<Stream> ConnectHappyEyeballsAsync(
        SocketsHttpConnectionContext context,
        bool preferIpv4,
        TimeSpan perAttemptTimeout,
        Func<IPAddress, bool>? ipValidator,
        CancellationToken ct)
    {
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;

        IPAddress[] resolved = IPAddress.TryParse(host, out var literalIp)
            ? [literalIp]
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

        if (resolved.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        if (ipValidator is not null)
        {
            foreach (var ip in resolved)
            {
                if (!ipValidator(ip))
                    throw new HttpRequestException($"Blocked connection to disallowed IP address {ip} for host '{host}'.");
            }
        }

        var candidates = OrderAddresses(resolved, preferIpv4);
        if (candidates.Count == 0)
            throw new SocketException((int)SocketError.AddressNotAvailable);

        // Single candidate fast path
        if (candidates.Count == 1)
        {
            var sock = await TryConnectSingleAsync(candidates[0], port, perAttemptTimeout, ct).ConfigureAwait(false);
            return new NetworkStream(sock, ownsSocket: true);
        }

        using var winnerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var inFlight = new List<Task<Socket?>>(candidates.Count);
        Exception? firstFailure = null;
        int nextIdx = 0;

        Task<Socket?> StartNext()
        {
            var ip = candidates[nextIdx++];
            return Task.Run(async () =>
            {
                try
                {
                    return await TryConnectSingleAsync(ip, port, perAttemptTimeout, winnerCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !winnerCts.IsCancellationRequested)
                {
                    Interlocked.CompareExchange(ref firstFailure, ex, null);
                    return null;
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }, CancellationToken.None);
        }

        try
        {
            inFlight.Add(StartNext());

            while (inFlight.Count > 0)
            {
                Task completed;
                if (nextIdx < candidates.Count)
                {
                    var delayTask = Task.Delay(StaggerDelayMs, winnerCts.Token);
                    var waitList = new Task[inFlight.Count + 1];
                    for (int i = 0; i < inFlight.Count; i++) waitList[i] = inFlight[i];
                    waitList[inFlight.Count] = delayTask;

                    completed = await Task.WhenAny(waitList).ConfigureAwait(false);
                    if (completed == delayTask)
                    {
                        if (ct.IsCancellationRequested) break;
                        inFlight.Add(StartNext());
                        continue;
                    }
                }
                else
                {
                    completed = await Task.WhenAny(inFlight).ConfigureAwait(false);
                }

                var sockTask = (Task<Socket?>)completed;
                inFlight.Remove(sockTask);

                Socket? connected = await sockTask.ConfigureAwait(false);
                if (connected is not null)
                {
                    winnerCts.Cancel();
                    // Dispose any other sockets that happen to finish racing right as we win
                    DisposeRemainingInBackground(inFlight);
                    return new NetworkStream(connected, ownsSocket: true);
                }

                // Attempt failed fast (e.g. instant ECONNREFUSED on IPv6) -> immediately launch next candidate without waiting 250ms
                if (nextIdx < candidates.Count && !ct.IsCancellationRequested)
                {
                    inFlight.Add(StartNext());
                }
            }

            ct.ThrowIfCancellationRequested();
            throw firstFailure ?? new SocketException((int)SocketError.TimedOut);
        }
        catch
        {
            winnerCts.Cancel();
            DisposeRemainingInBackground(inFlight);
            throw;
        }
    }

    private static async Task<Socket> TryConnectSingleAsync(
        IPAddress ip,
        int port,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attemptCts.CancelAfter(timeout);

        try
        {
            await socket.ConnectAsync(new IPEndPoint(ip, port), attemptCts.Token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            try { socket.Dispose(); } catch { }
            throw;
        }
    }

    private static void DisposeRemainingInBackground(List<Task<Socket?>> remaining)
    {
        if (remaining.Count == 0) return;
        var copy = remaining.ToArray();
        _ = Task.Run(async () =>
        {
            foreach (var t in copy)
            {
                try
                {
                    var s = await t.ConfigureAwait(false);
                    s?.Dispose();
                }
                catch { }
            }
        });
    }
}
