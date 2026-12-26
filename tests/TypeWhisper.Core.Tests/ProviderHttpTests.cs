using System.Net;
using System.Net.Sockets;
using System.Text;
using TypeWhisper.Plugins.Shared.Net;

namespace TypeWhisper.Core.Tests;

/// <summary>
///     How cloud plugins open connections. The type is file-linked into this project (see the .csproj).
///     A listener whose accept queue is full stands in for a black-holed address: Linux drops the
///     connection attempt without an answer.
/// </summary>
public sealed class ProviderHttpTests
{
    private static readonly TimeSpan s_generous = TimeSpan.FromSeconds(20);

    // Loopback addresses that share one port, so the test needs no IPv6 and no real network.
    private static readonly IPAddress s_first = IPAddress.Parse("127.0.0.2");
    private static readonly IPAddress s_second = IPAddress.Parse("127.0.0.3");

    [Fact]
    public async Task ConnectAsync_UsesTheNextAddress_WhenTheFirstNeverAnswers()
    {
        using var good = Listen(s_second, 0, backlog: 8);
        var port = ((IPEndPoint)good.LocalEndPoint!).Port;
        using var silent = Listen(s_first, port, backlog: 0);
        using var queued = await FillAcceptQueueAsync(silent);

        using var socket = await ProviderHttp
            .ConnectAsync([s_first, s_second], port, CancellationToken.None)
            .WaitAsync(s_generous);

        Assert.Equal(s_second, ((IPEndPoint)socket.RemoteEndPoint!).Address.MapToIPv4());
    }

    [Fact]
    public async Task ConnectAsync_UsesTheNextAddress_WhenTheFirstRefuses()
    {
        using var good = Listen(s_second, 0, backlog: 8);

        using var socket = await ProviderHttp.ConnectAsync(
            [s_first, s_second], ((IPEndPoint)good.LocalEndPoint!).Port, CancellationToken.None);

        Assert.Equal(s_second, ((IPEndPoint)socket.RemoteEndPoint!).Address.MapToIPv4());
    }

    // A user can enter such a base URL; it needs a dual-mode socket.
    [Fact]
    public async Task ConnectAsync_ReachesAnIPv4MappedAddress()
    {
        using var good = Listen(s_first, 0, backlog: 8);

        using var socket = await ProviderHttp.ConnectAsync(
            [s_first.MapToIPv6()], ((IPEndPoint)good.LocalEndPoint!).Port, CancellationToken.None);

        Assert.True(socket.Connected);
    }

    [Fact]
    public async Task ConnectAsync_ReportsTheSocketError_WhenEveryAddressFails()
    {
        int port;
        using (var closed = Listen(s_first, 0, backlog: 1))
            port = ((IPEndPoint)closed.LocalEndPoint!).Port;

        var error = await Assert.ThrowsAsync<SocketException>(() => ProviderHttp.ConnectAsync(
            [s_first, s_second], port, CancellationToken.None));

        Assert.Equal(SocketError.ConnectionRefused, error.SocketErrorCode);
    }

    // The HTTP handler reports a connect timeout only when the exception carries its own token.
    [Fact]
    public async Task ConnectAsync_KeepsTheCallersToken_WhenCancelled()
    {
        using var silent = Listen(s_first, 0, backlog: 0);
        using var queued = await FillAcceptQueueAsync(silent);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProviderHttp.ConnectAsync(
            [s_first], ((IPEndPoint)silent.LocalEndPoint!).Port, cts.Token));

        Assert.Equal(cts.Token, error.CancellationToken);
    }

    [Fact]
    public async Task ConnectAsync_ProbesIdleConnections()
    {
        using var good = Listen(s_first, 0, backlog: 8);

        using var socket = await ProviderHttp.ConnectAsync(
            [s_first], ((IPEndPoint)good.LocalEndPoint!).Port, CancellationToken.None);

        Assert.NotEqual(0, (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)!);
        var idle = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime)!;
        var interval = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval)!;
        var probes = (int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount)!;
        // Well inside the handler's one-minute pool, or a dead connection is reused before it is noticed.
        Assert.InRange(idle + interval * probes, 1, 15);
    }

    [Fact]
    public void AlternateFamilies_KeepsTheResolversOrder_AndInterleavesTheOtherFamily()
    {
        IPAddress six1 = IPAddress.Parse("2001:db8::1"), six2 = IPAddress.Parse("2001:db8::2"),
            six3 = IPAddress.Parse("2001:db8::3"), four1 = IPAddress.Parse("192.0.2.1");

        Assert.Equal([six1, four1, six2, six3], ProviderHttp.AlternateFamilies([six1, six2, six3, four1]));
        Assert.Equal([four1, six1, six2], ProviderHttp.AlternateFamilies([four1, six1, six2]));
        Assert.Equal([four1], ProviderHttp.AlternateFamilies([four1]));
    }

    [Theory]
    [InlineData(true, "/moved")]
    [InlineData(false, "/start")]
    public async Task CreateHandler_FollowsRedirectsOnlyWhenAllowed(bool allow, string lastPath)
    {
        using var server = Listen(IPAddress.Loopback, 0, backlog: 8);
        var port = ((IPEndPoint)server.LocalEndPoint!).Port;
        var serving = ServeAsync(server, line => line.Contains("/start", StringComparison.Ordinal)
            ? "HTTP/1.1 302 Found\r\nLocation: /moved\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        using var client = new HttpClient(ProviderHttp.CreateHandler(allow));

        using var response = await client.GetAsync(
            new Uri($"http://127.0.0.1:{port}/start"), CancellationToken.None);

        Assert.Equal(lastPath, response.RequestMessage!.RequestUri!.AbsolutePath);
        server.Dispose();
        await serving;
    }

    [Fact]
    public async Task CreateHandler_ConnectsThroughAProxy()
    {
        using var proxy = Listen(IPAddress.Loopback, 0, backlog: 8);
        var port = ((IPEndPoint)proxy.LocalEndPoint!).Port;
        var requestLine = "";
        var serving = ServeAsync(proxy, line =>
        {
            requestLine = line;
            return "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        });
        using var handler = ProviderHttp.CreateHandler();
        handler.Proxy = new WebProxy($"http://127.0.0.1:{port}");
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync(
            new Uri("http://provider.invalid/v1"), CancellationToken.None);

        Assert.Equal("GET http://provider.invalid/v1 HTTP/1.1", requestLine);
        proxy.Dispose();
        await serving;
    }

    // An unreachable provider must fail well before the plugin's own request limit (30 s to 10 min).
    [Fact]
    public void CreateHandler_LimitsConnectingButNotTheRequest()
    {
        using var handler = ProviderHttp.CreateHandler();

        Assert.InRange(handler.ConnectTimeout, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));
    }

    private static Socket Listen(IPAddress address, int port, int backlog)
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(address, port));
        listener.Listen(backlog);
        return listener;
    }

    // Linux queues backlog + 1 connections and then drops further attempts silently.
    private static async Task<Socket> FillAcceptQueueAsync(Socket listener)
    {
        var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await client.ConnectAsync(listener.LocalEndPoint!);
        return client;
    }

    private static async Task ServeAsync(Socket listener, Func<string, string> respond)
    {
        try
        {
            while (true)
            {
                using var connection = await listener.AcceptAsync();
                await using var stream = new NetworkStream(connection);
                using var reader = new StreamReader(stream, Encoding.ASCII);
                var requestLine = await reader.ReadLineAsync() ?? "";
                while (await reader.ReadLineAsync() is { Length: > 0 })
                {
                }

                await stream.WriteAsync(Encoding.ASCII.GetBytes(respond(requestLine)));
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // The test closed the listener.
        }
    }
}
