using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Server;

namespace RedStrata.Mcp.Transports;

/// <summary>
/// Newline-delimited JSON over a pair of text streams. Stdout must carry only protocol messages;
/// diagnostics go to the <see cref="Logger"/> supplied by the host.
/// </summary>
public sealed class StdioTransport : IMcpTransport
{
    private const int ReadChunk = 4096;

    private readonly McpServer _server;
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly Logger _logger;
    private readonly object _writeLock = new();
    private readonly HashSet<Task> _inFlight = new();
    private readonly object _flightLock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private McpSession? _session;
    private Task? _loop;

    /// <param name="server">The request handler.</param>
    /// <param name="input">Client-to-server stream (usually Console.In).</param>
    /// <param name="output">Server-to-client stream (usually Console.Out). Must not be used for logs.</param>
    /// <param name="logger">Diagnostics logger.</param>
    public StdioTransport(McpServer server, TextReader input, TextWriter output, Logger logger)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _logger = logger.For("mcp.stdio");
    }

    /// <inheritdoc />
    public Task Completion => _completion.Task;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_server.Options.Enabled)
            throw new InvalidOperationException("MCP is disabled. Set McpServerOptions.Enabled to start a transport.");
        if (_loop is not null)
            throw new InvalidOperationException("Transport already started.");

        _session = McpSession.Create();
        _server.Notifications = WriteLine;
        using CancellationTokenRegistration reg = cancellationToken.Register(() => _stop.Cancel());
        _loop = Task.Run(() => ReadLoopAsync(_stop.Token));
        _loop.ContinueWith(t => _completion.TrySetResult(), TaskScheduler.Default);
        _logger.Info("stdio MCP transport started.");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        _stop.Cancel();
        if (_loop is not null)
        {
            Task pending;
            lock (_flightLock)
            {
                pending = Task.WhenAll(new List<Task>(_inFlight));
            }
            await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }
        _session?.CancelAll();
        _server.Notifications = null;
        _completion.TrySetResult();
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var assembler = new LineAssembler(_server.Options.MaxMessageBytes);
        char[] buffer = new char[ReadChunk];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await _input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read == 0) break;

                int start = 0;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != '\n') continue;
                    assembler.Append(buffer, start, i - start);
                    start = i + 1;
                    if (assembler.Overflowed)
                    {
                        WriteLine(JsonRpc.Error(NullIdElement, McpErrorCodes.InvalidRequest, "Message too large."));
                    }
                    else
                    {
                        string line = assembler.TakeLine();
                        if (line.Length > 0) Dispatch(line, ct);
                    }
                    assembler.Reset();
                }
                if (start < read) assembler.Append(buffer, start, read - start);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _logger.Error("stdio read loop failed.", ex);
        }

        Task[] tasks;
        lock (_flightLock) tasks = new List<Task>(_inFlight).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private void Dispatch(string line, CancellationToken ct)
    {
        McpSession session = _session!;
        Task task = Task.Run(async () =>
        {
            try
            {
                string? response = await _server.HandleMessageAsync(line, session, ct).ConfigureAwait(false);
                if (response is not null) WriteLine(response);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Shutting down.
            }
            catch (Exception ex)
            {
                _logger.Error("stdio message handling failed.", ex);
            }
        }, ct);

        lock (_flightLock)
        {
            _inFlight.Add(task);
        }
        _ = task.ContinueWith(t =>
        {
            lock (_flightLock) _inFlight.Remove(t);
        }, TaskScheduler.Default);
    }

    private void WriteLine(string json)
    {
        lock (_writeLock)
        {
            _output.Write(json);
            _output.Write('\n');
            _output.Flush();
        }
    }

    private static readonly JsonElement NullIdElement = JsonDocument.Parse("null").RootElement;


    /// <summary>Accumulates characters of one line up to a byte budget without unbounded growth.</summary>
    private sealed class LineAssembler
    {
        private readonly int _limit;
        private readonly StringBuilder _sb = new();
        private bool _overflowed;

        public LineAssembler(int limit) => _limit = limit;

        public bool Overflowed => _overflowed;

        public void Append(char[] buffer, int start, int count)
        {
            if (_overflowed || count <= 0) return;
            if (_sb.Length + count > _limit)
            {
                _overflowed = true;
                _sb.Clear();
                return;
            }
            _sb.Append(buffer, start, count);
        }

        public string TakeLine()
        {
            int len = _sb.Length;
            if (len > 0 && _sb[len - 1] == '\r') _sb.Length = len - 1;
            return _sb.ToString();
        }

        public void Reset()
        {
            _sb.Clear();
            _overflowed = false;
        }
    }
}
