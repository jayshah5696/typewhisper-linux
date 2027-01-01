using System.Net;
using System.Net.Sockets;

// File-linked into each cloud plugin and Core.Tests, so per-assembly usage checks misfire.
// ReSharper disable CheckNamespace, MemberCanBePrivate.Global
namespace TypeWhisper.Plugins.Shared.Net;

/// <summary>
///     How cloud plugins open connections. A plain <see cref="HttpClient" /> reuses a pooled connection
///     for a minute even when a network change killed it, and tries a host's addresses one by one, so a
///     dead connection or an unreachable IPv6 address holds a dictation until the request times out.
/// </summary>
internal static class ProviderHttp
{
    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(10);

    // RFC 8305's recommended delay before trying the next address alongside the current one.
    private static readonly TimeSpan s_nextAddressDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>A handler with <see cref="HttpClient" />'s defaults, including the system proxy.</summary>
    internal static SocketsHttpHandler CreateHandler(bool allowAutoRedirect = true, IWebProxy? proxy = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            ConnectTimeout = s_connectTimeout,
            ConnectCallback = static async (context, ct) =>
            {
                // The proxy's endpoint when one applies.
                var endpoint = context.DnsEndPoint;
                var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, endpoint.AddressFamily, ct);
                var socket = await ConnectAsync(AlternateFamilies(addresses), endpoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
        if (proxy is not null)
            handler.Proxy = proxy;
        return handler;
    }

    /// <summary>Keeps the resolver's order within each family and alternates, starting with its first choice.</summary>
    internal static IPAddress[] AlternateFamilies(IPAddress[] addresses) =>
        addresses
            .GroupBy(address => address.AddressFamily)
            .SelectMany(family => family.Select((address, rank) => (address, rank)))
            .OrderBy(entry => entry.rank)
            .Select(entry => entry.address)
            .ToArray();

    /// <summary>
    ///     Connects to the first address that answers. The next address starts when the current one fails
    ///     or stays silent for a moment; the slower attempts are then cancelled.
    /// </summary>
    internal static async Task<Socket> ConnectAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        using var attemptsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempts = new List<Task<Socket>>();
        var started = 0;
        try
        {
            while (true)
            {
                if (started < addresses.Length)
                    attempts.Add(ConnectAsync(new IPEndPoint(addresses[started++], port), attemptsCts.Token));

                var answered = Task.WhenAny(attempts);
                if (started < addresses.Length
                    && await Task.WhenAny(answered, Task.Delay(s_nextAddressDelay, attemptsCts.Token)) != answered)
                {
                    continue;
                }

                var attempt = await answered;
                attempts.Remove(attempt);
                if (attempt.IsCompletedSuccessfully)
                    return await attempt;

                _ = CloseWhenConnectedAsync(attempt);
                if (attempts.Count == 0 && started == addresses.Length)
                {
                    // The handler reports its connect timeout only for its own token.
                    ct.ThrowIfCancellationRequested();
                    return await attempt;
                }
            }
        }
        finally
        {
            await attemptsCts.CancelAsync();
            foreach (var attempt in attempts)
                _ = CloseWhenConnectedAsync(attempt);
        }
    }

    private static async Task<Socket> ConnectAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        // Dual-mode, as in the default handler, so IPv4-mapped addresses work too.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // The kernel closes a dead idle connection after about nine seconds, so the pool drops it
            // instead of sending the next request into it. Six probes one second apart ride out packet
            // loss and a short Wi-Fi gap while a request waits for its reply. Probes stop while an upload is unacknowledged,
            // so this never cuts off a slow one. TCP_USER_TIMEOUT would: it also fires when a live
            // server pauses reading.
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 3);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 1);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6);
            await socket.ConnectAsync(endpoint, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    ///     Drops an attempt that lost. It can still connect before it sees the cancellation, and its failure
    ///     must count as observed: the app reports every unobserved task exception as a diagnostic.
    /// </summary>
    internal static async Task CloseWhenConnectedAsync(Task<Socket> attempt)
    {
        await ((Task)attempt).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (attempt.IsCompletedSuccessfully)
            (await attempt).Dispose();
    }
}
