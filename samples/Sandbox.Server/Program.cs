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
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.Server.BuiltIn;
using RedStrata.Server.Cli;
using RedStrata.Server.Config;
using RedStrata.Server.Identity;

namespace Sandbox.Server;

/// <summary>Sandbox dedicated server host: rs-server-style command line, running <see cref="Sandbox.Game.SandboxModule"/>.</summary>
public static class Program
{
    private const int ExitOk = 0;
    private const int ExitConfigError = 1;
    private const int ExitUsageOrIo = 2;

    private const string Usage =
        "Usage: Sandbox.Server [--config <path>] [--create-config <path>] [--run-seconds N]\n" +
        "  --config <path>          Server config JSON (default: built-in defaults)\n" +
        "  --create-config <path>   Write a commented default config and exit\n" +
        "  --run-seconds N          Stop after N seconds (1..86400); default runs until Ctrl+C\n" +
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
            Console.Error.WriteLine($"Sandbox.Server: {ex.Message}");
            Console.Error.WriteLine("Run 'Sandbox.Server --help' for usage.");
            return ExitUsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                   or ArgumentException or SocketException)
        {
            Console.Error.WriteLine($"Sandbox.Server: {ex.Message}");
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
                Console.Error.WriteLine($"Sandbox.Server: refusing to overwrite existing file '{cli.CreatePath}'");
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

        string baseDir = cli.ConfigPath is null ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(cli.ConfigPath)) ?? ".";

        var crypto = new BclCryptoProvider();
        (ISigningKey identityKey, string fingerprint) = ServerIdentity.LoadOrCreate(
            fs, Path.Combine(baseDir, config.IdentityKeyFile), crypto);

        HostedWorldOptions hosted = SandboxDefaults.CreateHostedWorld(config, baseDir, fs);
        var metrics = new MetricsRegistry();
        var logs = new RingLogSink();
        ILogSink sink = new FanOutLogSink(new ConsoleLogSink(Console.Error), logs);
        var logger = new Logger(sink, "sandbox.server");

        GameServerOptions options = ServerConfigOptions.ToOptions(
            config, hosted, identityKey, fingerprint, crypto, Sandbox.Game.SandboxProtocol.CreateNetConfig(), SandboxDefaults.ContentHash(config));

        using UdpDatagramSocket socket = BindSocket(config.Port);
        var clock = new MonotonicClock();
        var modules = new IGameModule[] { new Sandbox.Game.SandboxModule(logger) };
        using var server = new GameServer(options, socket, clock, modules, logger, metrics);

        Console.WriteLine($"Sandbox server '{config.Name}'");
        Console.WriteLine($"  port {config.Port}, max players {config.MaxPlayers}, tick rate {config.TickRate} Hz");
        Console.WriteLine($"  world '{config.WorldDir}', seed {config.Seed}, view radius {config.ViewRadiusChunks} chunks");
        // From another machine, put the address of this one in place of 127.0.0.1.
        var local = NetAddress.FromIp(new IPEndPoint(IPAddress.Loopback, config.Port));
        Console.WriteLine($"  join with: --connect {NetAddress.Format(local, Convert.FromHexString(fingerprint))}");
        Console.WriteLine("Press Ctrl+C to shut down.");

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            RunLoop(server, config.TickRate, cli.RunSeconds, stop.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            server.Shutdown();
            Console.WriteLine("Shut down cleanly.");
        }
        return ExitOk;
    }

    private static void RunLoop(GameServer server, int tickRate, int? runSeconds, CancellationToken ct)
    {
        TimeSpan period = TimeSpan.FromSeconds(1.0 / tickRate);
        TimeSpan? deadline = runSeconds is int s ? TimeSpan.FromSeconds(s) : null;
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

    private static UdpDatagramSocket BindSocket(int port)
    {
        try
        {
            var v6 = new UdpDatagramSocket(new IPEndPoint(IPAddress.IPv6Any, port));
            Console.WriteLine($"  bound UDP [::]:{port} (dual-stack)");
            return v6;
        }
        catch (SocketException)
        {
            var v4 = new UdpDatagramSocket(new IPEndPoint(IPAddress.Any, port));
            Console.WriteLine($"  bound UDP 0.0.0.0:{port} (IPv4 only)");
            return v4;
        }
    }
}
