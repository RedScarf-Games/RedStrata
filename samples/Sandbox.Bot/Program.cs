using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RedStrata.Client;
using RedStrata.Net;
using RedStrata.Net.Discovery;
using Sandbox.Game;

namespace Sandbox.Bot;

/// <summary>Joins a Sandbox server with a <see cref="Bot"/>.</summary>
public static class Program
{
    /// <summary>Entry point.</summary>
    public static int Main(string[] args)
    {
        BotOptions options;
        try
        {
            options = BotOptions.Parse(args);
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine(e.Message + "\n" + BotOptions.Usage);
            return 2;
        }

        (NetAddress? server, byte[] fingerprint) = (options.Server, options.Fingerprint);
        if (server is null)
        {
            var found = LanDiscovery.Find(SandboxProtocol.Id, SandboxProtocol.CreateNetConfig().ProtocolVersion, TimeSpan.FromSeconds(3), first: true)
                .FirstOrDefault(s => s.Fingerprint is { Length: 32 });
            if (found is null) return Fail("There is no server on the local network.");
            (server, fingerprint) = (found.Address, found.Fingerprint!);
        }

        using RemoteWorld world = RemoteWorld.Connect(Bot.Options(server.Value, fingerprint, options.Name));
        var bot = new Bot(world, options.Seed);
        var time = Stopwatch.StartNew();
        for (int second = 1; time.Elapsed.TotalSeconds < options.Seconds; Thread.Sleep(5))
        {
            bot.Update();
            if (world.State == RemoteState.Closed) return Fail(world.CloseReason!);
            if (time.Elapsed.TotalSeconds < second) continue;
            Console.WriteLine($"[{options.Name}] t={second++}s {world.State} pos={bot.Position} steps={bot.Steps} digs={bot.Digs}");
        }

        return world.State == RemoteState.Playing ? 0 : Fail("The world did not arrive in time.");
    }

    private static int Fail(string why)
    {
        Console.Error.WriteLine(why);
        return 1;
    }
}
