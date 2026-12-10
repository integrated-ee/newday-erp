using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Spike.Harness;

/// <summary>
/// An in-process TCP proxy between Npgsql and PostgreSQL, so a fault can cut a live connection
/// the way a network failure does: both sockets are reset (RST), the client sees an I/O error
/// on its next read and the server sees the peer vanish and rolls back.
/// </summary>
/// <remarks>
/// Connections are found by backend process id, read from the BackendKeyData message during
/// startup. That needs a plaintext connection, so the proxied connection string turns TLS and
/// GSS encryption off. A server that insists on TLS (e.g. Azure) cannot be used with network
/// faults; run the fault workload against local Docker.
/// </remarks>
public sealed class NetworkFaultProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _upstreamHost;
    private readonly int _upstreamPort;
    private readonly ConcurrentDictionary<int, Link> _byPid = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _acceptLoop;

    private NetworkFaultProxy(string upstreamHost, int upstreamPort)
    {
        _upstreamHost = upstreamHost;
        _upstreamPort = upstreamPort;
        _listener.Start();
        _acceptLoop = AcceptLoop();
    }

    /// <summary>Starts a proxy to the server in <paramref name="connectionString"/>.</summary>
    public static NetworkFaultProxy Start(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        return new NetworkFaultProxy(b.Host ?? "localhost", b.Port);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The same connection string, pointed at the proxy, plaintext.</summary>
    public string Proxied(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString)
    {
        Host = "127.0.0.1",
        Port = Port,
        SslMode = SslMode.Disable,
        GssEncryptionMode = GssEncryptionMode.Disable,
    }.ConnectionString;

    /// <summary>Resets the connection serving backend <paramref name="pid"/> now. False if unknown.</summary>
    public bool Sever(int pid)
    {
        if (!_byPid.TryGetValue(pid, out var link)) return false;
        link.Abort();
        return true;
    }

    /// <summary>
    /// Lets the next client request on backend <paramref name="pid"/> through, then resets the
    /// connection as soon as the server starts replying, dropping the reply. False if unknown.
    /// </summary>
    public bool LoseNextReply(int pid)
    {
        if (!_byPid.TryGetValue(pid, out var link)) return false;
        link.ArmReplyLoss();
        return true;
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try { client = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
            _ = Task.Run(() => Serve(client), CancellationToken.None);
        }
    }

    private async Task Serve(Socket client)
    {
        var server = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        client.NoDelay = true;
        var link = new Link(client, server);
        int? pid = null;
        try
        {
            await server.ConnectAsync(_upstreamHost, _upstreamPort, _stop.Token).ConfigureAwait(false);
            var up = ClientToServer(link);
            var down = ServerToClient(link, p => { pid = p; _byPid[p] = link; });
            await Task.WhenAny(up, down).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A broken proxied connection only ends that connection.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            if (pid is { } p) _byPid.TryRemove(new KeyValuePair<int, Link>(p, link));
            link.Close();
        }
    }

    private async Task ClientToServer(Link link)
    {
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var n = await link.Client.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).ConfigureAwait(false);
            if (n == 0) return;
            link.OnRequestForwarding();
            await link.Server.SendAsync(buffer.AsMemory(0, n), SocketFlags.None, _stop.Token).ConfigureAwait(false);
        }
    }

    private async Task ServerToClient(Link link, Action<int> onBackendPid)
    {
        // Startup: parse framed messages (type byte, int32 length) until BackendKeyData ('K').
        var header = new byte[5];
        while (true)
        {
            if (!await ReceiveExactly(link.Server, header).ConfigureAwait(false)) return;
            var body = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1)) - 4];
            if (!await ReceiveExactly(link.Server, body).ConfigureAwait(false)) return;
            await link.Client.SendAsync(header, SocketFlags.None, _stop.Token).ConfigureAwait(false);
            await link.Client.SendAsync(body, SocketFlags.None, _stop.Token).ConfigureAwait(false);
            if (header[0] == (byte)'K')
            {
                onBackendPid(BinaryPrimitives.ReadInt32BigEndian(body));
                break;
            }
        }

        var buffer = new byte[16 * 1024];
        while (true)
        {
            var n = await link.Server.ReceiveAsync(buffer, SocketFlags.None, _stop.Token).ConfigureAwait(false);
            if (n == 0) return;
            if (link.ShouldDropReply())
            {
                link.Abort();
                return;
            }
            await link.Client.SendAsync(buffer.AsMemory(0, n), SocketFlags.None, _stop.Token).ConfigureAwait(false);
        }
    }

    private async Task<bool> ReceiveExactly(Socket socket, byte[] buffer)
    {
        for (var read = 0; read < buffer.Length;)
        {
            var n = await socket.ReceiveAsync(buffer.AsMemory(read), SocketFlags.None, _stop.Token).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        foreach (var link in _byPid.Values) link.Close();
        await _acceptLoop.ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>One proxied connection: the client-facing and server-facing sockets.</summary>
    private sealed class Link(Socket client, Socket server)
    {
        private const int Normal = 0, Armed = 1, AwaitingReply = 2;
        private int _state;

        public Socket Client { get; } = client;
        public Socket Server { get; } = server;

        public void ArmReplyLoss() => Volatile.Write(ref _state, Armed);

        /// <summary>Called before forwarding client bytes: an armed link now waits for the reply to drop.</summary>
        public void OnRequestForwarding() => Interlocked.CompareExchange(ref _state, AwaitingReply, Armed);

        public bool ShouldDropReply() => Volatile.Read(ref _state) == AwaitingReply;

        /// <summary>Abrupt close: linger 0 makes both sockets send RST instead of FIN.</summary>
        public void Abort()
        {
            foreach (var s in new[] { Client, Server })
            {
                try { s.LingerState = new LingerOption(true, 0); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
                s.Dispose();
            }
        }

        public void Close()
        {
            Client.Dispose();
            Server.Dispose();
        }
    }
}
