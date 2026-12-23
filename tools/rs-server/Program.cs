using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Hosting;
using RedStrata.Mcp.BuiltIn;
using RedStrata.Mcp.Server;
using RedStrata.Mcp.Transports;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.Server.BuiltIn;
using RedStrata.Server.Config;
using RedStrata.Server.Mcp;
using RedStrata.Server.Cli;
using RedStrata.Server.Identity;

namespace RedStrata.ServerTool;

/// <summary>Entry point for the dedicated server host: argument parsing, wiring and exit-code policy.</summary>
public static class Program
{
    private const int ExitOk = 0;
    private const int ExitConfigError = 1;
    private const int ExitUsageOrIo = 2;

    /// <summary>Application protocol id; clients must present the same value.</summary>
    private const ulong ProtocolId = 0x52454453_43415201UL;

    private const int McpBudgetMs = 2;

    private const string Usage =
        "Usage: rs-server [--config <path>] [--mcp-stdio] [--create-config <path>]\n" +
        "  --config <path>          Server config JSON (default: built-in defaults)\n" +
        "  --mcp-stdio              Serve MCP over stdin/stdout (requires mcp.stdio in config)\n" +
        "  --create-config <path>   Write a commented default config and exit\n" +
        "  --help                   Show this help\n" +
        "Exit codes: 0 ok, 1 config errors, 2 usage or I/O error.";

    /// <summary>Process entry point.</summary>
    public static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (ServerArgs.UsageException ex)
        {
            Console.Error.WriteLine($"rs-server: {ex.Message}");
            Console.Error.WriteLine("Run 'rs-server --help' for usage.");
            return ExitUsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                   or ArgumentException or SocketException)
        {
            Console.Error.WriteLine($"rs-server: {ex.Message}");
            return ExitUsageOrIo;
        }
    }


    private static int Run(string[] args)
    {
        ServerArgs.CliOptions cli = ServerArgs.Parse(args);
        if (cli.ShowHelp)
        {
            Console.WriteLine(Usage);
            return ExitOk;
        }

        var fs = new PhysicalFileSystem();

        if (cli.CreatePath is not null)
        {
            if (fs.FileExists(cli.CreatePath))
            {
                Console.Error.WriteLine($"rs-server: refusing to overwrite existing file '{cli.CreatePath}'");
                return ExitUsageOrIo;
            }
            fs.WriteAllBytesAtomic(cli.CreatePath, ServerConfigLoader.DefaultText());
            Console.WriteLine($"Wrote default config to {cli.CreatePath}");
            return ExitOk;
        }

        var diags = new List<ConfigDiagnostic>();
        ServerConfig? config = cli.ConfigPath is null
            ? ServerConfigLoader.Parse("{}"u8, diags)
            : ServerConfigLoader.Load(fs, cli.ConfigPath, diags);

        foreach (ConfigDiagnostic d in diags)
        {
            Console.Error.WriteLine(d.ToString());
        }
        if (config is null)
        {
            return ExitConfigError;
        }

        if (cli.McpStdio && !config.Mcp.Stdio)
        {
            Console.Error.WriteLine("rs-server: --mcp-stdio given but mcp.stdio is false in config");
            return ExitUsageOrIo;
        }

        string baseDir = cli.ConfigPath is null ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(cli.ConfigPath)) ?? ".";

        // With MCP over stdio, stdout belongs to the protocol; all human-readable output goes to stderr.
        TextWriter info = cli.McpStdio ? Console.Error : Console.Out;

        (ISigningKey identityKey, string fingerprint) = ServerIdentity.LoadOrCreate(
            fs, Path.Combine(baseDir, config.IdentityKeyFile), new BclCryptoProvider());

        var crypto = new BclCryptoProvider();
        HostedWorldOptions hosted = SandboxDefaults.CreateHostedWorld(config, baseDir, fs);
        var metrics = new MetricsRegistry();
        var logs = new RingLogSink();
        ILogSink sink = new FanOutLogSink(new ConsoleLogSink(Console.Error), logs);
        var logger = new Logger(sink, "server");

        McpServer? mcp = null;
        Action<GameServer> pump = _ => mcp?.PumpHostThread(TimeSpan.FromMilliseconds(McpBudgetMs));
        GameServerOptions options = ServerConfigOptions.ToOptions(
            config, hosted, identityKey, fingerprint, crypto, ProtocolId, SandboxDefaults.ContentHash(config), pump);

        using var socket = BindSocket(config.Port, info);
        var clock = new MonotonicClock();
        var modules = new IGameModule[] { new CoreGameModule() };
        var server = new GameServer(options, socket, clock, modules, logger, metrics);

        var transports = new List<IMcpTransport>();
        if (config.Mcp.Enabled)
        {
            var mcpOptions = new McpServerOptions { Enabled = true };
            mcpOptions.Http.BindAddress = "127.0.0.1";
            mcpOptions.Http.Port = config.Mcp.HttpPort;
            mcp = new McpServer(mcpOptions, logger.For("mcp"));
            EngineTools.Register(mcp.Tools, metrics, logs);
            WorldMcpTools.Register(mcp.Tools, server);
            WorldMcpTools.RegisterResources(mcp.Resources, server);
            transports.Add(new HttpTransport(mcp, logger.For("mcp.http")));
            if (cli.McpStdio)
            {
                transports.Add(new StdioTransport(mcp, Console.In, Console.Out, logger.For("mcp.stdio")));
            }
        }

        info.WriteLine($"RedStrata server '{config.Name}'");
        info.WriteLine($"  port {config.Port}, max players {config.MaxPlayers}, tick rate {config.TickRate} Hz");
        info.WriteLine($"  world '{config.WorldDir}', generator '{config.Generator}', seed {config.Seed}");
        info.WriteLine($"  view radius {config.ViewRadiusChunks} chunks, autosave {config.AutosaveSeconds} s");
        info.WriteLine($"  identity fingerprint {fingerprint}");
        info.WriteLine($"  MCP enabled: {config.Mcp.Enabled}" +
                       (mcp is null ? string.Empty : $" (http 127.0.0.1:{config.Mcp.HttpPort})"));
        if (config.Mcp.AllowRemote)
        {
            info.WriteLine("  warning: mcp.allowRemote is set but remote MCP is not wired; serving loopback only");
        }
        info.WriteLine("Press Ctrl+C to shut down.");

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        int exit = ExitOk;
        try
        {
            foreach (IMcpTransport t in transports)
            {
                t.StartAsync(stop.Token).GetAwaiter().GetResult();
            }
            RunLoop(server, config.TickRate, cli.RunSeconds, stop.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            server.Shutdown();
            foreach (IMcpTransport t in transports)
            {
                t.StopAsync().GetAwaiter().GetResult();
            }
            info.WriteLine("Shut down cleanly.");
        }
        return exit;
    }

    private static void RunLoop(GameServer server, int tickRate, int? runSeconds, CancellationToken ct)
    {
        TimeSpan period = TimeSpan.FromSeconds(1.0 / tickRate);
        var deadline = runSeconds is int s ? TimeSpan.FromSeconds(s) : (TimeSpan?)null;
        var watch = Stopwatch.StartNew();
        TimeSpan next = TimeSpan.Zero;

        while (!ct.IsCancellationRequested)
        {
            if (deadline is TimeSpan d && watch.Elapsed >= d)
            {
                break;
            }
            server.Step();
            next += period;
            TimeSpan wait = next - watch.Elapsed;
            if (wait > TimeSpan.Zero)
            {
                ct.WaitHandle.WaitOne(wait);
            }
            else if (wait < -period)
            {
                next = watch.Elapsed; // fell far behind: resynchronise instead of spinning
            }
        }
    }

    private static UdpDatagramSocket BindSocket(int port, TextWriter info)
    {
        try
        {
            var v6 = new UdpDatagramSocket(new IPEndPoint(IPAddress.IPv6Any, port));
            info.WriteLine($"  bound UDP [::]:{port} (dual-stack)");
            return v6;
        }
        catch (SocketException)
        {
            var v4 = new UdpDatagramSocket(new IPEndPoint(IPAddress.Any, port));
            info.WriteLine($"  bound UDP 0.0.0.0:{port} (IPv4 only)");
            return v4;
        }
    }

}
