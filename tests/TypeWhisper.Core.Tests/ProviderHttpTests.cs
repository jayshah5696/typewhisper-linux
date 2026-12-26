using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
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

    // The app writes a diagnostic report for every unobserved task exception, so an address that
    // merely lost must not leave one behind.
    [Theory]
    [InlineData("failure, then success")]
    [InlineData("several failures, then success")]
    [InlineData("only failures")]
    [InlineData("silent loser")]
    [InlineData("cancellation after a failure")]
    [InlineData("connect timeout of the handler")]
    public async Task Connecting_LeavesNoUnobservedException(string scenario)
    {
        using var good = Listen(s_second, 0, backlog: 128);
        var port = ((IPEndPoint)good.LocalEndPoint!).Port;
        // Nothing listens on the first address unless the scenario needs it to stay silent.
        var needsSilence = scenario is "silent loser" or "cancellation after a failure" or "connect timeout of the handler";
        using var silent = needsSilence ? Listen(s_first, port, backlog: 0) : null;
        using var queued = silent is null ? null : await FillAcceptQueueAsync(silent);
        IPAddress refused = IPAddress.Parse("127.0.0.4"), refusedToo = IPAddress.Parse("127.0.0.5");

        await AssertNothingUnobservedAsync(() => scenario switch
        {
            "failure, then success" => ConnectAndCloseAsync([refused, s_second], port),
            "several failures, then success" => ConnectAndCloseAsync([refused, refusedToo, s_second], port),
            "only failures" => ConnectAndCloseAsync([refused, refusedToo], port),
            "silent loser" => ConnectAndCloseAsync([s_first, s_second], port),
            "cancellation after a failure" => ConnectAndCloseAsync([refused, s_first], port, TimeSpan.FromMilliseconds(50)),
            "connect timeout of the handler" => RequestWithShortConnectTimeoutAsync(port),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        });
    }

    // Whatever a late loser throws, nobody is left to see it.
    [Fact]
    public Task CloseWhenConnectedAsync_LeavesNoUnobservedException_WhateverTheLoserThrows() =>
        AssertNothingUnobservedAsync(async () =>
        {
            var loser = new TaskCompletionSource<Socket>();
            var closing = ProviderHttp.CloseWhenConnectedAsync(loser.Task);
            loser.SetException(new NotSupportedException(nameof(ProviderHttp)));
            await Task.WhenAny(closing);
        });

    [Fact]
    public async Task CloseWhenConnectedAsync_ClosesALoserThatConnectsLate()
    {
        using var good = Listen(s_first, 0, backlog: 8);
        var loser = new TaskCompletionSource<Socket>();
        var closing = ProviderHttp.CloseWhenConnectedAsync(loser.Task);
        var socket = await FillAcceptQueueAsync(good);

        loser.SetResult(socket);
        await closing;

        Assert.True(socket.SafeHandle.IsClosed);
    }

    // Faulted tasks report when they are finalized, so nothing here may keep one alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task AssertNothingUnobservedAsync(Func<Task> act)
    {
        var unobserved = new ConcurrentQueue<string>();
        void Record(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            // Tests of other classes run at the same time.
            var text = args.Exception.ToString();
            if (text.Contains(nameof(ProviderHttp), StringComparison.Ordinal))
                unobserved.Enqueue(text);
        }

        TaskScheduler.UnobservedTaskException += Record;
        try
        {
            for (var i = 0; i < 5; i++)
                await act();
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            for (var i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Record;
        }

        Assert.Empty(unobserved);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task ConnectAndCloseAsync(IPAddress[] addresses, int port, TimeSpan? cancelAfter = null)
    {
        using var cts = new CancellationTokenSource(cancelAfter ?? s_generous);
        try
        {
            using var socket = await ProviderHttp.ConnectAsync(addresses, port, cts.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            // The scenario ends this way; only what is left behind matters.
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task RequestWithShortConnectTimeoutAsync(int port)
    {
        using var handler = ProviderHttp.CreateHandler();
        handler.ConnectTimeout = TimeSpan.FromMilliseconds(50);
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<TaskCanceledException>(
            () => client.GetAsync(new Uri($"http://{s_first}:{port}/"), CancellationToken.None));
        Assert.IsType<TimeoutException>(error.InnerException);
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
