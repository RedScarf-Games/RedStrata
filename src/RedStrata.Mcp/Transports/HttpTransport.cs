using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Server;

namespace RedStrata.Mcp.Transports;

/// <summary>
/// A Streamable HTTP subset of the MCP transport, hand-written on TcpListener.
/// Serves POST /mcp (application/json responses only), rejects GET with 405, and ends sessions on DELETE.
/// Binds loopback by default. Bearer tokens are compared as SHA-256 digests in constant time and never logged.
/// </summary>
public sealed class HttpTransport : IMcpTransport
{
    /// <summary>The single MCP endpoint path.</summary>
    public const string EndpointPath = "/mcp";

    /// <summary>Session header name.</summary>
    public const string SessionHeader = "Mcp-Session-Id";

    /// <summary>Protocol version header name.</summary>
    public const string ProtocolVersionHeader = "MCP-Protocol-Version";

    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxHeaderLines = 100;

    private readonly McpServer _server;
    private readonly Logger _logger;
    private readonly object _lock = new();
    private readonly Dictionary<string, McpSession> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _connections = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;
    private Task? _accept;
    private byte[]? _tokenHash;

    /// <param name="server">The request handler.</param>
    /// <param name="logger">Diagnostics logger. Tokens are never logged.</param>
    public HttpTransport(McpServer server, Logger logger)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _logger = logger.For("mcp.http");
    }

    /// <summary>The bound local port. Useful when <see cref="McpHttpOptions.Port"/> is 0.</summary>
    public int Port
    {
        get
        {
            TcpListener listener = _listener ?? throw new InvalidOperationException("Transport not started.");
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    /// <inheritdoc />
    public Task Completion => _completion.Task;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        McpServerOptions options = _server.Options;
        if (!options.Enabled)
            throw new InvalidOperationException("MCP is disabled. Set McpServerOptions.Enabled to start a transport.");
        if (_listener is not null)
            throw new InvalidOperationException("Transport already started.");
        if (!IPAddress.TryParse(options.Http.BindAddress, out IPAddress? address))
            throw new ArgumentException("BindAddress must be an IP address.");

        string? token = options.Http.BearerToken;
        if (token is not null && token.Length == 0)
            throw new ArgumentException("BearerToken must not be empty when set.");
        if (!IPAddress.IsLoopback(address) && token is null)
            throw new InvalidOperationException("Binding to a non-loopback address requires a BearerToken.");
        if (token is not null)
            _tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));

        var listener = new TcpListener(address, options.Http.Port);
        listener.Start();
        _listener = listener;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _accept = Task.Run(() => AcceptLoopAsync(_stop.Token));
        _logger.Info("MCP HTTP transport listening on " + address + ":" + Port + EndpointPath);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        _stop?.Cancel();
        _listener?.Stop();

        Task[] connections;
        lock (_lock) connections = new List<Task>(_connections).ToArray();
        await Task.WhenAny(Task.WhenAll(connections), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        if (_accept is not null)
            await Task.WhenAny(_accept, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);

        lock (_lock)
        {
            foreach (McpSession session in _sessions.Values) session.CancelAll();
            _sessions.Clear();
        }
        _completion.TrySetResult();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                Task task = Task.Run(() => HandleConnectionAsync(client, ct));
                lock (_lock) _connections.Add(task);
                _ = task.ContinueWith(done =>
                {
                    lock (_lock) _connections.Remove(done);
                }, TaskScheduler.Default);
            }
        }
        catch (Exception ex) when (ct.IsCancellationRequested || ex is ObjectDisposedException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _logger.Error("HTTP accept loop failed.", ex);
        }
        finally
        {
            _completion.TrySetResult();
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            requestCts.CancelAfter(_server.Options.RequestTimeout);
            try
            {
                await ServeAsync(stream, requestCts.Token).ConfigureAwait(false);
            }
            catch (HttpError error)
            {
                await SafeWriteAsync(stream, error.Status, error.Reason, null, null).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!serverCt.IsCancellationRequested)
            {
                await SafeWriteAsync(stream, 504, "Gateway Timeout", null, null).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Client went away.
            }
            catch (SocketException)
            {
                // Client went away.
            }
            catch (Exception ex) when (!serverCt.IsCancellationRequested)
            {
                _logger.Error("HTTP request handling failed.", ex);
                await SafeWriteAsync(stream, 500, "Internal Server Error", null, null).ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(NetworkStream stream, CancellationToken ct)
    {
        HttpRequest req = await ReadRequestAsync(stream, ct).ConfigureAwait(false);

        if (req.Path != EndpointPath) throw new HttpError(404, "Not Found");

        if (req.Headers.TryGetValue("Origin", out string? origin) && !OriginAllowed(origin))
            throw new HttpError(403, "Forbidden");

        if (_tokenHash is not null && !Authorized(req))
            throw new HttpError(401, "Unauthorized", "WWW-Authenticate: Bearer\r\n");

        if (req.Headers.TryGetValue(ProtocolVersionHeader, out string? protocolVersion)
            && !McpProtocolVersions.IsSupported(protocolVersion))
            throw new HttpError(400, "Unsupported MCP-Protocol-Version");

        switch (req.Method)
        {
            case "POST":
                await HandlePostAsync(stream, req, ct).ConfigureAwait(false);
                break;
            case "DELETE":
                await HandleDeleteAsync(stream, req).ConfigureAwait(false);
                break;
            default:
                throw new HttpError(405, "Method Not Allowed", "Allow: POST, DELETE\r\n");
        }
    }

    private async Task HandlePostAsync(NetworkStream stream, HttpRequest req, CancellationToken ct)
    {
        if (!IsJsonContentType(req.Headers))
            throw new HttpError(415, "Unsupported Media Type");

        string body;
        try
        {
            body = new UTF8Encoding(false, true).GetString(req.Body ?? Array.Empty<byte>());
        }
        catch (DecoderFallbackException)
        {
            throw new HttpError(400, "Body is not valid UTF-8");
        }

        bool init = IsInitialize(body);
        McpSession session;
        if (init)
        {
            lock (_lock)
            {
                if (_sessions.Count >= _server.Options.Http.MaxSessions)
                    throw new HttpError(503, "Too many sessions");
            }
            session = McpSession.Create();
        }
        else
        {
            if (!req.Headers.TryGetValue(SessionHeader, out string? sessionId))
                throw new HttpError(400, "Mcp-Session-Id header required");
            lock (_lock)
            {
                if (!_sessions.TryGetValue(sessionId, out McpSession? existing))
                    throw new HttpError(404, "Unknown session");
                session = existing;
            }
        }

        string? response = await _server.HandleMessageAsync(body, session, ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested) throw new HttpError(504, "Gateway Timeout");

        string? extra = null;
        if (init)
        {
            if (!session.Initialized)
            {
                session.CancelAll();
            }
            else
            {
                lock (_lock)
                {
                    if (_sessions.Count >= _server.Options.Http.MaxSessions)
                    {
                        session.CancelAll();
                        throw new HttpError(503, "Too many sessions");
                    }
                    _sessions[session.Id] = session;
                }
                extra = SessionHeader + ": " + session.Id + "\r\n";
            }
        }

        if (response is null)
        {
            await WriteAsync(stream, 202, "Accepted", null, null, extra).ConfigureAwait(false);
        }
        else
        {
            await WriteAsync(stream, 200, "OK", "application/json", response, extra).ConfigureAwait(false);
        }
    }

    private async Task HandleDeleteAsync(NetworkStream stream, HttpRequest req)
    {
        if (!req.Headers.TryGetValue(SessionHeader, out string? sessionId))
            throw new HttpError(400, "Mcp-Session-Id header required");

        McpSession? removed;
        lock (_lock)
        {
            if (!_sessions.Remove(sessionId, out removed))
                throw new HttpError(404, "Unknown session");
        }
        removed.CancelAll();
        await WriteAsync(stream, 200, "OK", null, null, null).ConfigureAwait(false);
    }

    private bool OriginAllowed(string origin)
    {
        if (origin.Length == 0) return false;
        if (Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) && uri.IsLoopback) return true;
        foreach (string allowed in _server.Options.Http.AllowedOrigins)
        {
            if (string.Equals(allowed, origin, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private bool Authorized(HttpRequest req)
    {
        if (!req.Headers.TryGetValue("Authorization", out string? value)) return false;
        const string prefix = "Bearer ";
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        byte[] presented = SHA256.HashData(Encoding.UTF8.GetBytes(value.Substring(prefix.Length).Trim()));
        return CryptographicOperations.FixedTimeEquals(presented, _tokenHash!);
    }

    private static bool IsJsonContentType(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Content-Type", out string? value)) return false;
        int semi = value.IndexOf(';');
        string media = (semi < 0 ? value : value.Substring(0, semi)).Trim();
        return string.Equals(media, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInitialize(string body)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("method", out JsonElement method)
                && method.ValueKind == JsonValueKind.String
                && method.GetString() == "initialize";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<HttpRequest> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buf = new byte[MaxHeaderBytes];
        int len = 0;
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            if (len == buf.Length) throw new HttpError(431, "Request Header Fields Too Large");
            int n = await stream.ReadAsync(buf.AsMemory(len), ct).ConfigureAwait(false);
            if (n == 0) throw new HttpError(400, "Incomplete request");
            int from = Math.Max(0, len - 3);
            len += n;
            for (int i = from; i + 3 < len; i++)
            {
                if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                {
                    headerEnd = i;
                    break;
                }
            }
        }

        string head = Encoding.ASCII.GetString(buf, 0, headerEnd);
        string[] lines = head.Split("\r\n");
        if (lines.Length > MaxHeaderLines) throw new HttpError(431, "Too many headers");

        string[] requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            throw new HttpError(400, "Bad request line");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int colon = line.IndexOf(':');
            if (colon <= 0) throw new HttpError(400, "Malformed header");
            string name = line.Substring(0, colon).Trim();
            string value = line.Substring(colon + 1).Trim();
            if (headers.ContainsKey(name)) throw new HttpError(400, "Duplicate header");
            headers[name] = value;
        }

        if (headers.ContainsKey("Transfer-Encoding")) throw new HttpError(501, "Transfer-Encoding is not supported");

        string target = requestLine[1];
        int query = target.IndexOf('?');
        string path = query < 0 ? target : target.Substring(0, query);
        string method = requestLine[0];

        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out string? cl))
        {
            if (!int.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                throw new HttpError(400, "Invalid Content-Length");
        }

        byte[]? body = null;
        if (method == "POST")
        {
            if (!headers.ContainsKey("Content-Length")) throw new HttpError(411, "Length Required");
            if (contentLength > _server.Options.Http.MaxRequestBytes) throw new HttpError(413, "Content Too Large");

            body = new byte[contentLength];
            int bodyStart = headerEnd + 4;
            int have = Math.Min(len - bodyStart, contentLength);
            if (have > 0) Buffer.BlockCopy(buf, bodyStart, body, 0, have);
            while (have < contentLength)
            {
                int n = await stream.ReadAsync(body.AsMemory(have), ct).ConfigureAwait(false);
                if (n == 0) throw new HttpError(400, "Incomplete body");
                have += n;
            }
        }

        return new HttpRequest(method, path, headers, body);
    }

    private static Task SafeWriteAsync(Stream stream, int status, string reason, string? contentType, string? body)
    {
        try
        {
            return WriteAsync(stream, status, reason, contentType, body, null);
        }
        catch (Exception)
        {
            return Task.CompletedTask;
        }
    }

    private static async Task WriteAsync(Stream stream, int status, string reason, string? contentType,
        string? body, string? extraHeaders)
    {
        byte[] payload = body is null ? Array.Empty<byte>() : new UTF8Encoding(false).GetBytes(body);
        var head = new StringBuilder(256);
        head.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
        if (contentType is not null) head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        head.Append("Content-Length: ").Append(payload.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("Connection: close\r\n");
        if (extraHeaders is not null) head.Append(extraHeaders);
        head.Append("\r\n");

        byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(headBytes).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private sealed class HttpRequest
    {
        public HttpRequest(string method, string path, Dictionary<string, string> headers, byte[]? body)
        {
            Method = method;
            Path = path;
            Headers = headers;
            Body = body;
        }

        public string Method { get; }
        public string Path { get; }
        public Dictionary<string, string> Headers { get; }
        public byte[]? Body { get; }
    }

    private sealed class HttpError : Exception
    {
        public HttpError(int status, string reason, string? extraHeaders = null) : base(reason)
        {
            Status = status;
            Reason = reason;
            ExtraHeaders = extraHeaders;
        }

        public int Status { get; }
        public string Reason { get; }
        public string? ExtraHeaders { get; }
    }
}
